using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Ui;
using Base.Service;
using Base.Web;
using Base.Web.Files;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The file part (decision 407, FILE-01 to FILE-05): what the first bytes say a file is, how a name is cleaned, where the bytes are, the upload that streams (limits and the quota abort before the last byte, no partial file), the owner's download with its
/// headers, the isolation of people, the link and the public door (token, expiry, revoke, limit, rate, no oracle, audit without the token) and the upkeep. The security part is first.
/// </summary>
public partial class FileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Enumerable.Range(0, 200).Select(i => (byte)i)];      // the real signature: 0x89 is one byte (a text literal would make two)

    // ---- the pure parts ----

    [Fact]
    public void The_first_bytes_decide_the_type_from_a_small_list_and_everything_else_is_binary_or_plain_text()
    {
        Assert.Equal("image/png", FileKinds.Sniff(Png));
        Assert.Equal("image/png", FileKinds.Sniff(Convert.FromHexString("89504E470D0A1A0A0000000D49484452")));      // the head of a real PNG file, written as hex so no text encoding can change it
        Assert.Equal("image/jpeg", FileKinds.Sniff([0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10]));
        Assert.Equal("image/gif", FileKinds.Sniff("GIF89a...."u8));
        Assert.Equal("image/webp", FileKinds.Sniff("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.Equal("application/pdf", FileKinds.Sniff("%PDF-1.7\n%..."u8));
        Assert.Equal("application/zip", FileKinds.Sniff("PK\x03\x04...."u8));
        Assert.Equal("text/plain", FileKinds.Sniff("Just some words.\nAnd a line, with umlauts: äöü\n"u8));
        // markup is text and nothing more: it has no signature, so it can never become a type a browser runs
        Assert.Equal("text/plain", FileKinds.Sniff("<!doctype html><script>alert(1)</script>"u8));
        Assert.Equal("text/plain", FileKinds.Sniff("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"u8));
        Assert.Equal("application/octet-stream", FileKinds.Sniff("a\0b"u8));
        Assert.Equal("application/octet-stream", FileKinds.Sniff([]));
        Assert.Equal("application/octet-stream", FileKinds.Sniff([0x80, 0x81, 0x82, 0x83]));
        // a character cut off by the end of the sample is no fault
        Assert.Equal("text/plain", FileKinds.Sniff([.. "abc"u8.ToArray(), 0xC3]));
        // the type a response carries is on the list, whatever an old row says
        Assert.Equal("application/octet-stream", FileKinds.Served("text/html"));
        Assert.Equal("application/octet-stream", FileKinds.Served("image/svg+xml"));
        Assert.Equal("image/png", FileKinds.Served("image/png"));
        Assert.DoesNotContain("text/html", FileKinds.Inline);
        Assert.DoesNotContain("image/svg+xml", FileKinds.Inline);
        Assert.DoesNotContain("text/plain", FileKinds.Inline);
        Assert.Equal("text/html", FileKinds.CleanDeclared("Text/HTML; charset=utf-8"));
        Assert.Equal("", FileKinds.CleanDeclared("not a type"));
        Assert.Equal("", FileKinds.CleanDeclared("a/b/c"));
        Assert.Equal("", FileKinds.CleanDeclared("text/html\r\nSet-Cookie: x=y"));
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..\\..\\windows\\win.ini", "win.ini")]
    [InlineData("/abs/olute/path.txt", "path.txt")]
    [InlineData("C:\\dir\\report.pdf", "report.pdf")]
    [InlineData("a\r\nb: c.txt", "ab_ c.txt")]
    [InlineData("a\u0000b.txt", "ab.txt")]
    [InlineData("evil\u202Etxt.exe", "eviltxt.exe")]
    [InlineData("   .hidden  ", "hidden")]
    [InlineData("...", "file")]
    [InlineData("", "file")]
    [InlineData("a<b>:c\"d|e?f*g.txt", "a_b__c_d_e_f_g.txt")]
    [InlineData("Ärger mit Übung.pdf", "Ärger mit Übung.pdf")]
    public void A_name_is_cleaned_to_a_plain_name_never_a_path(string raw, string expected) => Assert.Equal(expected, FileNames.Clean(raw));

    [Fact]
    public void A_long_name_is_cut_but_keeps_its_ending_and_never_splits_a_character()
    {
        var name = FileNames.Clean(new string('a', 400) + ".pdf");
        Assert.Equal(FileNames.Max, name.Length);
        Assert.EndsWith(".pdf", name);
        var emoji = FileNames.Clean(string.Concat(Enumerable.Repeat("\U0001F600", 200)));
        Assert.True(emoji.Length <= FileNames.Max);
        Assert.DoesNotContain('\uFFFD', emoji);
        Assert.True(emoji.EnumerateRunes().All(r => r.Value == 0x1F600));
    }

    [Fact]
    public void The_bytes_are_on_disk_under_the_id_alone_in_two_levels_of_folders()
    {
        var disk = new FileDisk("/data");
        var id = Guid.Parse("0123abcd-0000-4000-8000-000000000001");
        Assert.Equal("/data/files/01/23/0123abcd000040008000000000000001", disk.PathOf(id));
        // whatever a person typed, the path holds nothing but hex under the root
        Assert.Matches("^/data/files/[0-9a-f]{2}/[0-9a-f]{2}/[0-9a-f]{32}$", disk.PathOf(Guid.NewGuid()));
        Assert.StartsWith(disk.Root + "/", disk.TempFolder + "/");
    }

    [Fact]
    public void An_owner_key_and_a_token_have_a_fixed_shape()
    {
        Assert.True(FileRules.OwnerKeyOk(null));
        Assert.True(FileRules.OwnerKeyOk(""));
        Assert.True(FileRules.OwnerKeyOk("item:42"));
        Assert.True(FileRules.OwnerKeyOk("item:00000000-0000-7000-8000-000000000001"));
        foreach (var bad in new[] { "item", ":42", "item:", "it em:42", "item:4 2", "../x", "item:../x", "item:42/..", "item:42\n", new string('a', 41) + ":1", "item:" + new string('1', 65), "a:b:c" })
            Assert.False(FileRules.OwnerKeyOk(bad), bad);
        var (token, hash) = FileRules.NewToken();
        Assert.Equal(FileRules.TokenLength, token.Length);
        Assert.True(FileRules.TokenShape(token));
        Assert.Equal(32, hash.Length);
        Assert.Equal(hash, FileRules.HashOf(token));
        Assert.NotEqual(token, FileRules.NewToken().Token);
        Assert.False(FileRules.TokenShape(token + "x"));
        Assert.False(FileRules.TokenShape(token[..^1]));
        Assert.False(FileRules.TokenShape(token[..^1] + "+"));
        Assert.False(FileRules.TokenShape(null));
    }

    [Fact]
    public void The_limits_follow_the_settings_with_their_defaults_and_the_largest_file_never_exceeds_the_space()
    {
        Assert.Equal((50L << 20, 2048L << 20), FileLimits.Of([]));
        Assert.Equal((5L << 20, 100L << 20), FileLimits.Of([("files.max_mb", "5"), ("files.quota_mb", "100")]));
        Assert.Equal((10L << 20, 10L << 20), FileLimits.Of([("files.max_mb", "50"), ("files.quota_mb", "10")]));       // the largest file is cut to the space
        Assert.Equal((50L << 20, 2048L << 20), FileLimits.Of([("files.max_mb", "0"), ("files.quota_mb", "-4")]));        // nonsense is the default
        Assert.Equal((50L << 20, 2048L << 20), FileLimits.Of([("files.max_mb", "x"), ("files.quota_mb", "99999999999")]));
    }

    [Fact]
    public void A_person_has_three_uploads_at_once_and_a_place_comes_back_when_one_ends()
    {
        var uploads = new FileUploads();
        var person = Guid.NewGuid();
        var a = uploads.TryEnter(person);
        var b = uploads.TryEnter(person);
        var c = uploads.TryEnter(person);
        Assert.NotNull(a); Assert.NotNull(b); Assert.NotNull(c);
        Assert.Null(uploads.TryEnter(person));                       // the fourth
        Assert.NotNull(uploads.TryEnter(Guid.NewGuid()));            // another person is not in the way
        b!.Dispose(); b.Dispose();                                    // twice is once
        var d = uploads.TryEnter(person);
        Assert.NotNull(d);
        Assert.Null(uploads.TryEnter(person));
    }

    // ---- a running app ----

    private sealed class World : IAsyncDisposable
    {
        public TestDb Db = null!;
        public StartAppKit Kit = null!;
        public RealPerson Ann = null!, Ben = null!;
        public string Data = "";

        public static async Task<World> CreateAsync(Func<BaseAppOptions, BaseAppOptions>? options = null, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null, int? maxMb = null, int? quotaMb = null)
        {
            var w = new World { Data = Path.Combine(Path.GetTempPath(), "base-files-" + Guid.NewGuid().ToString("N")) };
            Directory.CreateDirectory(w.Data);
            w.Db = await TestDb.CreateAsync(migrate: false);
            w.Kit = await StartAppKit.StartAsync(w.Db, options: options, configure: b => { b.Configuration["BASE_DATA"] = w.Data; configure?.Invoke(b); });
            w.Ann = await w.Kit.AddRealPersonAsync("ann", "member");
            w.Ben = await w.Kit.AddRealPersonAsync("ben", "member");
            if (maxMb is { } m) await w.Db.ExecAsync("insert into instance_settings (key, value) values ('files.max_mb', $1::jsonb)", m.ToString());
            if (quotaMb is { } q) await w.Db.ExecAsync("insert into instance_settings (key, value) values ('files.quota_mb', $1::jsonb)", q.ToString());
            return w;
        }

        public string[] Stored() => Directory.Exists(Path.Combine(Data, "files")) ? Directory.GetFiles(Path.Combine(Data, "files"), "*", SearchOption.AllDirectories) : [];

        public string[] Kept() => [.. Stored().Where(p => !InTemp(p))];

        private bool InTemp(string path) => path.StartsWith(Path.Combine(Data, "files", "tmp") + Path.DirectorySeparatorChar, StringComparison.Ordinal);

        public string[] Temps() => [.. Stored().Where(InTemp)];

        public HttpRequestMessage Upload(TestPerson? who, string? token, byte[] bytes, string filename = "a.txt", string? type = "text/plain", string? owner = null, string? back = null, bool tokenFirst = true, string? origin = "default", bool omitFile = false)
        {
            var content = new MultipartFormDataContent("----base-test-boundary");
            if (tokenFirst && token is not null) content.Add(new StringContent(token), "_token");
            if (owner is not null) content.Add(new StringContent(owner), "owner");
            if (back is not null) content.Add(new StringContent(back), "return");
            if (!omitFile)
            {
                var file = new ByteArrayContent(bytes);
                if (type is not null) file.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
                content.Add(file, "file", filename);
            }
            if (!tokenFirst && token is not null) content.Add(new StringContent(token), "_token");
            var req = new HttpRequestMessage(HttpMethod.Post, "/files/upload") { Content = content };
            if (who is not null) req.Headers.Add("Cookie", StartAppKit.Cookie + "=" + who.Token);
            if (origin is not null) req.Headers.Add("Origin", origin == "default" ? Kit.Origin : origin);
            return req;
        }

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage r) => Kit.Client.SendAsync(r, Ct);

        public Task<HttpResponseMessage> UploadAsync(RealPerson who, byte[] bytes, string filename = "a.txt", string? type = "text/plain", string? owner = null, string? back = null)
        {
            Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(1));       // the clock of a test stands still: the order of the files is the order of the uploads
            return SendAsync(Upload(who.Who, who.Who.FormToken, bytes, filename, type, owner, back));
        }

        public async Task<Guid> LastFileAsync(Guid? person = null) =>
            await Db.ScalarAsync<Guid>("select id from files where ($1::uuid is null or user_id = $1) order by created_at desc, id limit 1", person);

        public Task<HttpResponseMessage> GetAsync(string url, RealPerson? who = null, params (string, string)[] headers)
        {
            var req = Kit.Get(url, who?.Token);
            foreach (var (n, v) in headers) req.Headers.TryAddWithoutValidation(n, v);
            return SendAsync(req);
        }

        /// <summary>Makes a link as the person does, through the page: the form with the press of its button, the address of the answer.</summary>
        public async Task<string> LinkAsync(RealPerson who, Guid file, int days = 7, int? max = null)
        {
            var fields = new List<(string, string)> { ("days", days.ToString()), ("_confirms", "files.share") };
            if (max is { } m) fields.Add(("max", m.ToString()));
            var (response, html) = await Kit.SendFormAsync($"/files/{file}/share", who.Who, [.. fields]);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var found = TokenPattern().Match(html);
            Assert.True(found.Success, "the page shows the address once");
            return found.Groups[1].Value;
        }

        public ValueTask DisposeAsync()
        {
            try { Directory.Delete(Data, true); } catch (IOException) { /* a temp folder */ }
            return new ValueTask(Task.WhenAll(Kit.DisposeAsync().AsTask(), Db.DisposeAsync().AsTask()));
        }
    }

    [GeneratedRegex("""/f/([A-Za-z0-9_-]{43})""")]
    private static partial Regex TokenPattern();

    private static string Hint(HttpResponseMessage r) => StartAppKit.SetCookie(r, "startapp_hint").Value ?? "";

    // ---- the migration and the place of the module ----

    [Fact]
    public async Task The_tables_are_there_and_a_person_who_is_deleted_takes_their_rows_with_them()
    {
        await using var w = await World.CreateAsync();
        Assert.True(await w.Db.ScalarAsync<bool>("select to_regclass('files') is not null and to_regclass('file_links') is not null"));
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from schema_migrations where id like '%023_files%'"));
        Assert.Equal(HttpStatusCode.SeeOther, (await w.UploadAsync(w.Ann, Png, "p.png", "image/png")).StatusCode);
        var file = await w.LastFileAsync();
        await w.Db.ExecAsync("insert into file_links (id, file_id, user_id, token_hash, expires_at) values (gen_random_uuid(), $1, $2, $3, now() + interval '1 day')", file, w.Ann.Id, SHA256.HashData("x"u8));
        await w.Db.ExecAsync("delete from users where id = $1", w.Ann.Id);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
        // the bytes are not removed by the delete of the rows: the sweep does that once they are a day old (see the upkeep test)
        Assert.Single(w.Kept());
    }

    // ---- the upload ----

    [Fact]
    public async Task An_upload_is_stored_under_a_random_id_with_its_size_hash_and_the_sniffed_type_and_nothing_the_client_said_is_a_path()
    {
        await using var w = await World.CreateAsync();
        // the browser says this is HTML and calls it by a path that leaves the folder
        var response = await w.UploadAsync(w.Ann, Png, "../../../tmp/evil.html", "text/html", owner: "item:42", back: "/items");
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/items", StartAppKit.Location(response));
        Assert.Equal("files.saved", Hint(response));
        var id = await w.LastFileAsync();
        var row = (await w.Db.Data.QueryAsync("select name, media_type, declared_type, size, sha256, owner_key, user_id from files where id = $1", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetFieldValue<byte[]>(4), r.GetString(5), r.GetGuid(6)), Ct, id)).Single();
        Assert.Equal("evil.html", row.Item1);                      // the name is shown, cleaned, never a path
        Assert.Equal("image/png", row.Item2);                      // what the bytes say
        Assert.Equal("text/html", row.Item3);                      // what the browser said: kept, never served
        Assert.Equal(Png.Length, row.Item4);
        Assert.Equal(SHA256.HashData(Png), row.Item5);
        Assert.Equal("item:42", row.Item6);
        Assert.Equal(w.Ann.Id, row.Item7);
        // exactly one file on disk, at the place the id makes, with the bytes, and nothing left in tmp
        var disk = new FileDisk(w.Data);
        Assert.Equal([disk.PathOf(id)], w.Kept());
        Assert.Equal(Png, await File.ReadAllBytesAsync(disk.PathOf(id), Ct));
        Assert.Empty(w.Temps());
        // nothing was written outside the data folder
        Assert.False(File.Exists("/tmp/evil.html"));
        Assert.Equal([Path.Combine(w.Data, "files")], Directory.GetDirectories(w.Data));
    }

    [Fact]
    public async Task The_return_address_and_the_owner_key_are_checked_and_a_wrong_one_is_the_default()
    {
        await using var w = await World.CreateAsync();
        foreach (var back in new[] { "https://evil.example/x", "//evil.example", "javascript:alert(1)", "relative", "/a\r\nb" })
        {
            var r = await w.UploadAsync(w.Ann, "x"u8.ToArray(), back: back);
            Assert.Equal("/files", StartAppKit.Location(r));
        }
        // a wrong owner key is not stored: the file is the person's own, with no label
        await w.UploadAsync(w.Ann, "y"u8.ToArray(), owner: "../../x");
        Assert.Equal("", await w.Db.ScalarAsync<string>("select owner_key from files order by created_at desc limit 1"));
    }

    [Fact]
    public async Task The_upload_is_refused_without_the_own_origin_a_session_and_the_token_and_a_refused_post_stores_nothing()
    {
        await using var w = await World.CreateAsync();
        var bytes = "secret"u8.ToArray();
        Assert.Equal(HttpStatusCode.Forbidden, (await w.SendAsync(w.Upload(w.Ann.Who, w.Ann.Who.FormToken, bytes, origin: null))).StatusCode);                  // no Origin
        Assert.Equal(HttpStatusCode.Forbidden, (await w.SendAsync(w.Upload(w.Ann.Who, w.Ann.Who.FormToken, bytes, origin: "https://evil.example"))).StatusCode);   // another origin
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.SendAsync(w.Upload(null, w.Ann.Who.FormToken, bytes))).StatusCode);                                   // no session
        Assert.Equal(HttpStatusCode.Forbidden, (await w.SendAsync(w.Upload(w.Ann.Who, null, bytes))).StatusCode);                                                // no token
        Assert.Equal(HttpStatusCode.Forbidden, (await w.SendAsync(w.Upload(w.Ann.Who, "not-the-token", bytes))).StatusCode);                                     // a wrong token
        Assert.Equal(HttpStatusCode.Forbidden, (await w.SendAsync(w.Upload(w.Ann.Who, w.Ben.Who.FormToken, bytes))).StatusCode);                                 // the token of another person
        // the token must come FIRST: with the file in front of it nothing of the file is read, though the token is right
        Assert.Equal(HttpStatusCode.Forbidden, (await w.SendAsync(w.Upload(w.Ann.Who, w.Ann.Who.FormToken, bytes, tokenFirst: false))).StatusCode);
        // a body that is no multipart form
        var plain = new HttpRequestMessage(HttpMethod.Post, "/files/upload") { Content = new FormUrlEncodedContent([new("_token", w.Ann.Who.FormToken)]) };
        plain.Headers.Add("Cookie", StartAppKit.Cookie + "=" + w.Ann.Token);
        plain.Headers.Add("Origin", w.Kit.Origin);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.SendAsync(plain)).StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Empty(w.Stored());
        // a browser's form of the own page under no-referrer sends Origin null with the fetch site: accepted (SEC-04); a cross-site one is not
        var same = w.Upload(w.Ann.Who, w.Ann.Who.FormToken, bytes, origin: "null");
        same.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.SeeOther, (await w.SendAsync(same)).StatusCode);
        var cross = w.Upload(w.Ann.Who, w.Ann.Who.FormToken, bytes);
        cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.SendAsync(cross)).StatusCode);
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from files"));
    }

    [Fact]
    public async Task A_file_over_the_limit_stops_the_upload_and_leaves_no_partial_file_and_no_row()
    {
        await using var w = await World.CreateAsync(maxMb: 1);
        var big = new byte[(1 << 20) + 100];       // the request is inside the room the framing gets, so the file is read and cut off at the limit, not refused by its declared length
        Random.Shared.NextBytes(big);
        var response = await w.UploadAsync(w.Ann, big, "big.bin", "application/octet-stream");
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("files.err_too_large", Hint(response));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Empty(w.Stored());
        // exactly at the limit is fine
        var exact = await w.UploadAsync(w.Ann, big[..(1 << 20)], "exact.bin", "application/octet-stream");
        Assert.Equal("files.saved", Hint(exact));
        Assert.Equal(1 << 20, await w.Db.ScalarAsync<long>("select size from files"));
        // far over what the request may be is refused by its declared length before a byte is read
        var huge = await w.UploadAsync(w.Ann, new byte[(1 << 20) + (512 << 10)], "huge.bin");
        Assert.Equal("files.err_too_large", Hint(huge));
        Assert.Single(w.Kept());
        Assert.Empty(w.Temps());
    }

    [Fact]
    public async Task The_space_of_a_person_is_checked_while_the_file_streams_and_what_does_not_fit_leaves_nothing()
    {
        await using var w = await World.CreateAsync(maxMb: 1, quotaMb: 1);
        var part = new byte[600 << 10];
        Random.Shared.NextBytes(part);
        Assert.Equal("files.saved", Hint(await w.UploadAsync(w.Ann, part, "one.bin", "application/octet-stream")));
        // 600 KB more would be 1.17 MB of the 1 MB: refused part way, the partial file is gone
        var second = await w.UploadAsync(w.Ann, part, "two.bin", "application/octet-stream");
        Assert.Equal("files.err_quota", Hint(second));
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Single(w.Kept());
        Assert.Empty(w.Temps());
        // another person has a space of their own
        Assert.Equal("files.saved", Hint(await w.UploadAsync(w.Ben, part, "ben.bin", "application/octet-stream")));
        // deleting frees the space at once
        var first = await w.LastFileAsync(w.Ann.Id);
        var gone = await w.Kit.SendFormAsync($"/files/{first}/delete", w.Ann.Who);
        Assert.Equal(HttpStatusCode.SeeOther, gone.Response.StatusCode);
        Assert.Equal("files.saved", Hint(await w.UploadAsync(w.Ann, part, "three.bin", "application/octet-stream")));
    }

    [Fact]
    public async Task Two_uploads_that_run_together_cannot_both_fit_the_space_the_one_that_holds_is_under_the_lock()
    {
        await using var w = await World.CreateAsync(maxMb: 1, quotaMb: 1);
        var part = new byte[600 << 10];
        Random.Shared.NextBytes(part);
        // both pass the early check (nothing is stored yet); the row is written under the lock of the person, where the second finds the space used
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => w.UploadAsync(w.Ann, part, $"p{i}.bin", "application/octet-stream")));
        Assert.Equal(["files.err_quota", "files.saved"], results.Select(Hint).Order().ToArray());
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Single(w.Kept());                    // the loser's bytes were removed
        Assert.Empty(w.Temps());
    }

    [Fact]
    public async Task An_empty_upload_and_a_post_without_a_file_store_nothing_and_say_so()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal("files.err_empty", Hint(await w.UploadAsync(w.Ann, [])));
        Assert.Equal("files.err_none", Hint(await w.SendAsync(w.Upload(w.Ann.Who, w.Ann.Who.FormToken, [], omitFile: true))));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Empty(w.Stored());
    }

    [Fact]
    public async Task The_upload_form_of_the_item_page_sends_the_token_first_then_the_owner_and_where_to_return_and_the_file_last()
    {
        await using var w = await World.CreateAsync();
        await w.Kit.SeedItemsAsync(w.Ann.Id, 1);
        var item = await w.Db.ScalarAsync<Guid>("select id from sk_items limit 1");
        var (_, html) = await w.Kit.VisitAsync($"/items/{item}", w.Ann.Who);
        var token = html.IndexOf("name=\"_token\"", StringComparison.Ordinal);
        var owner = html.IndexOf("name=\"owner\"", StringComparison.Ordinal);
        var back = html.IndexOf("name=\"return\"", StringComparison.Ordinal);
        var file = html.IndexOf("type=\"file\"", StringComparison.Ordinal);
        Assert.True(token > 0 && token < owner && owner < back && back < file, "the fields come before the file, so the door can read them first");
        Assert.Contains("action=\"/files/upload\"", html);
        Assert.Contains("multipart/form-data", html);
        Assert.Contains($"value=\"item:{item}\"", html);
        Assert.Contains($"value=\"/items/{item}\"", html);
        // the whole way: the form's own post attaches the file, and the page lists it
        var up = await w.UploadAsync(w.Ann, Png, "photo.png", "image/png", owner: $"item:{item}", back: $"/items/{item}");
        Assert.Equal($"/items/{item}", StartAppKit.Location(up));
        var (_, after) = await w.Kit.VisitAsync($"/items/{item}", w.Ann.Who);
        Assert.Contains("photo.png", after);
        Assert.Contains("?inline=1", after);                        // a picture can be opened in the browser
    }

    // ---- the download of the owner ----

    [Fact]
    public async Task The_owner_downloads_as_an_attachment_with_the_type_the_bytes_say_nosniff_and_a_sandbox_and_nobody_else_gets_the_file()
    {
        await using var w = await World.CreateAsync();
        var html = "<!doctype html><script>alert(1)</script>"u8.ToArray();
        await w.UploadAsync(w.Ann, html, "Ärger; name=x.html", "text/html");
        var id = await w.LastFileAsync();
        var r = await w.GetAsync($"/files/{id}", w.Ann);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(html, await r.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("text/plain", r.Content.Headers.ContentType!.MediaType);          // sniffed: never the declared text/html
        var disposition = r.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal("Ärger; name=x.html", disposition.FileNameStar);                // encoded by the framework (RFC 5987), from the cleaned name: a semicolon in it is no second parameter
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        var csp = r.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'none'", csp);
        Assert.Contains("sandbox", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.True(r.Headers.CacheControl!.NoStore && r.Headers.CacheControl.Private);
        Assert.Equal("same-origin", r.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
        // asking for inline does not turn a text or html file into a page
        var inline = await w.GetAsync($"/files/{id}?inline=1", w.Ann);
        Assert.Equal("attachment", inline.Content.Headers.ContentDisposition!.DispositionType);
        // no session: nothing; another person: "not found", the same as an id that does not exist
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.GetAsync($"/files/{id}")).StatusCode);
        var other = await w.GetAsync($"/files/{id}", w.Ben);
        var unknown = await w.GetAsync($"/files/{Guid.NewGuid()}", w.Ben);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(Ct), await other.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync("/files/not-an-id", w.Ann)).StatusCode);
    }

    [Fact]
    public async Task A_picture_may_be_opened_inline_in_a_sandbox_a_pdf_inline_without_one_and_everything_else_is_a_download()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, Png, "p.png", "application/octet-stream");
        var png = await w.LastFileAsync();
        await w.UploadAsync(w.Ann, "%PDF-1.7\nbody"u8.ToArray(), "d.pdf", "text/plain");
        var pdf = await w.LastFileAsync();
        await w.UploadAsync(w.Ann, "PK\x03\x04 zip"u8.ToArray(), "z.zip", "text/html");
        var zip = await w.LastFileAsync();

        var image = await w.GetAsync($"/files/{png}?inline=1", w.Ann);
        Assert.Equal("inline", image.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("image/png", image.Content.Headers.ContentType!.MediaType);
        Assert.Contains("sandbox", image.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("attachment", (await w.GetAsync($"/files/{png}", w.Ann)).Content.Headers.ContentDisposition!.DispositionType);      // inline only when asked for

        var document = await w.GetAsync($"/files/{pdf}?inline=1", w.Ann);
        Assert.Equal("inline", document.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("application/pdf", document.Content.Headers.ContentType!.MediaType);
        Assert.DoesNotContain("sandbox", document.Headers.GetValues("Content-Security-Policy").Single());      // the browser's viewer would be stopped by it
        Assert.Contains("default-src 'none'", document.Headers.GetValues("Content-Security-Policy").Single());

        var archive = await w.GetAsync($"/files/{zip}?inline=1", w.Ann);
        Assert.Equal("attachment", archive.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("application/zip", archive.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task A_download_answers_a_range_and_has_the_hash_as_its_tag()
    {
        await using var w = await World.CreateAsync();
        var bytes = Enumerable.Range(0, 1000).Select(i => (byte)(i % 251)).ToArray();
        await w.UploadAsync(w.Ann, bytes, "r.bin", "application/octet-stream");
        var id = await w.LastFileAsync();
        var part = await w.GetAsync($"/files/{id}", w.Ann, ("Range", "bytes=100-199"));
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(bytes[100..200], await part.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("bytes 100-199/1000", part.Content.Headers.ContentRange!.ToString().Replace("bytes ", "bytes "));
        var whole = await w.GetAsync($"/files/{id}", w.Ann);
        Assert.Equal("\"" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..32] + "\"", whole.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task A_rule_of_the_app_may_let_another_person_read_a_file_and_is_never_asked_for_the_owner()
    {
        var rule = new Allow();
        await using var w = await World.CreateAsync(configure: b => b.Services.AddSingleton<IFileAccess>(rule));
        await w.UploadAsync(w.Ann, "shared note"u8.ToArray(), "n.txt", owner: "item:shared");
        await w.UploadAsync(w.Ann, "private note"u8.ToArray(), "p.txt", owner: "item:private");
        var shared = await w.Db.ScalarAsync<Guid>("select id from files where owner_key = 'item:shared'");
        var priv = await w.Db.ScalarAsync<Guid>("select id from files where owner_key = 'item:private'");
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync($"/files/{shared}", w.Ben)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync($"/files/{priv}", w.Ben)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync($"/files/{priv}", w.Ann)).StatusCode);
        Assert.Equal(["item:shared", "item:private"], rule.Asked);                  // Ben's two asks; Ann's own download asked nobody
        // the rule opens a download, never a change: Ben can neither delete nor share Ann's file
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await w.Kit.VisitAsync($"/files/{shared}/delete", w.Ben.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.VisitAsync($"/files/{shared}/share", w.Ben.Who)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.SendFormAsync($"/files/{shared}/delete", w.Ben.Who)).Response.StatusCode);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from files where deleted_at is not null"));
    }

    private sealed class Allow : IFileAccess
    {
        public List<string> Asked { get; } = [];

        public ValueTask<bool> MayReadAsync(Caller caller, StoredFile file, CancellationToken ct)
        {
            Asked.Add(file.OwnerKey);
            return ValueTask.FromResult(file.OwnerKey == "item:shared");
        }
    }

    // ---- people do not see each other's files ----

    [Fact]
    public async Task A_person_lists_deletes_and_shares_only_their_own_files_and_another_id_is_not_found_for_every_step()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "ann's"u8.ToArray(), "ann.txt");
        var annFile = await w.LastFileAsync();
        await w.UploadAsync(w.Ben, "ben's"u8.ToArray(), "ben.txt");
        var (_, annList) = await w.Kit.VisitAsync("/files", w.Ann.Who);
        var (_, benList) = await w.Kit.VisitAsync("/files", w.Ben.Who);
        Assert.Contains("ann.txt", annList); Assert.DoesNotContain("ben.txt", annList);
        Assert.Contains("ben.txt", benList); Assert.DoesNotContain("ann.txt", benList);
        // Ben's every step on Ann's file: the question, the share page, the post of each, a link
        foreach (var path in new[] { $"/files/{annFile}/delete", $"/files/{annFile}/share" })        // the delete is a post only (decision 484): its get is 405
        {
            Assert.Equal(path.EndsWith("/delete") ? HttpStatusCode.MethodNotAllowed : HttpStatusCode.NotFound, (await w.Kit.VisitAsync(path, w.Ben.Who)).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.SendFormAsync(path, w.Ben.Who, ("days", "7"))).Response.StatusCode);
        }
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from files where deleted_at is not null"));
        // and Ann's own link is not Ben's to take back
        var token = await w.LinkAsync(w.Ann, annFile);
        Assert.NotNull(token);
        var link = await w.Db.ScalarAsync<Guid>("select id from file_links");
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.SendFormAsync($"/files/links/{link}/revoke", w.Ben.Who)).Response.StatusCode);
        Assert.Null(await w.Db.ScalarAsync<DateTimeOffset?>("select revoked_at from file_links"));
    }

    // ---- deleting and the upkeep ----

    [Fact]
    public async Task A_deleted_file_is_gone_at_once_for_download_and_link_and_the_upkeep_removes_its_bytes_a_day_later()
    {
        var seen = new Seen();
        await using var w = await World.CreateAsync(configure: b => b.Services.AddSingleton<IFileObserver>(seen));
        await w.UploadAsync(w.Ann, "to be deleted"u8.ToArray(), "d.txt");
        var id = await w.LastFileAsync();
        Assert.Equal([id], seen.Saved);
        var token = await w.LinkAsync(w.Ann, id);
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync("/f/" + token)).StatusCode);

        var gone = await w.Kit.SendFormAsync($"/files/{id}/delete", w.Ann.Who);
        Assert.Equal(HttpStatusCode.SeeOther, gone.Response.StatusCode);
        Assert.StartsWith("files.deleted", Hint(gone.Response));       // with the Undo action behind it (decision 484)
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync($"/files/{id}", w.Ann)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync("/f/" + token)).StatusCode);
        Assert.DoesNotContain("d.txt", (await w.Kit.VisitAsync("/files", w.Ann.Who)).Html);
        Assert.Single(w.Kept());                                          // the bytes stay for a day

        var worker = w.Kit.App.Services.GetServices<IHostedService>().OfType<FilePurgeWorker>().Single();
        Assert.Equal((0, 0, 0), await worker.RunOnceAsync(Ct));            // not yet
        w.Kit.Accounts.Clock.Advance(FileRules.PurgeAfter + TimeSpan.FromMinutes(1));
        var done = await worker.RunOnceAsync(Ct);
        Assert.Equal(1, done.Purged);
        Assert.Empty(w.Kept());
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Equal([id], seen.Removed);
    }

    // ---- a save of the server (FileSaver): the same road as an upload ----

    private static FileSaver SaverOf(World w) => w.Kit.App.Services.GetRequiredService<FileSaver>();

    [Fact]
    public async Task A_save_of_the_server_stores_the_file_like_an_upload_with_the_sniffed_type_the_cleaned_name_and_tells_the_observers()
    {
        var seen = new Seen();
        await using var w = await World.CreateAsync(configure: b => b.Services.AddSingleton<IFileObserver>(seen));
        var saved = await SaverOf(w).SaveAsync(w.Ann.Who.Id, new MemoryStream("<!doctype html><script>alert(1)</script>"u8.ToArray()), "../../evil.html", "mail:42", Ct);
        Assert.True(saved.Ok);
        Assert.Equal("evil.html", saved.Value.Name);                         // never a path
        Assert.Equal("text/plain", saved.Value.MediaType);                   // what the bytes say, not what the name says
        Assert.Equal("mail:42", saved.Value.OwnerKey);
        Assert.Equal(w.Ann.Who.Id, saved.Value.UserId);
        var row = await w.Db.ScalarAsync<long>("select count(*) from files where id = $1 and user_id = $2 and size = $3", saved.Value.Id, w.Ann.Who.Id, saved.Value.Size);
        Assert.Equal(1L, row);
        Assert.Single(w.Kept());
        Assert.Empty(w.Temps());
        Assert.Equal([saved.Value.Id], seen.Saved);                          // told once, after the commit
        // a picture is a picture whatever the name says, and bytes that say nothing are binary whatever the name says
        var png = await SaverOf(w).SaveAsync(w.Ann.Who.Id, new MemoryStream(Png), "a.txt", ct: Ct);
        Assert.Equal("image/png", png.Value.MediaType);
        var random = new byte[2000];
        Random.Shared.NextBytes(random);
        random[0] = 0;
        var bin = await SaverOf(w).SaveAsync(w.Ann.Who.Id, new MemoryStream(random), "picture.png", ct: Ct);
        Assert.Equal("application/octet-stream", bin.Value.MediaType);
    }

    [Fact]
    public async Task A_save_of_the_server_that_does_not_fit_the_space_the_largest_file_or_is_empty_is_refused_and_leaves_no_row_and_no_bytes()
    {
        var seen = new Seen();
        await using var w = await World.CreateAsync(maxMb: 1, quotaMb: 1, configure: b => b.Services.AddSingleton<IFileObserver>(seen));
        var part = new byte[600 << 10];
        Random.Shared.NextBytes(part);
        Assert.True((await SaverOf(w).SaveAsync(w.Ann.Who.Id, new MemoryStream(part), "one.bin", ct: Ct)).Ok);
        var second = await SaverOf(w).SaveAsync(w.Ann.Who.Id, new MemoryStream(part), "two.bin", ct: Ct);      // 1.2 MB of a 1 MB space
        Assert.False(second.Ok);
        Assert.Equal("files.quota", second.Error!.Code);
        // larger than the largest file (for a person with room), and nothing at all
        var big = await SaverOf(w).SaveAsync(w.Ben.Who.Id, new MemoryStream(new byte[(1 << 20) + 1]), "big.bin", ct: Ct);
        Assert.Equal("files.too_large", big.Error!.Code);
        var none = await SaverOf(w).SaveAsync(w.Ben.Who.Id, new MemoryStream([]), "none.bin", ct: Ct);
        Assert.Equal("files.empty", none.Error!.Code);
        // another person has a space of their own
        Assert.True((await SaverOf(w).SaveAsync(w.Ben.Who.Id, new MemoryStream(part), "ben.bin", ct: Ct)).Ok);
        // a bad owner key is refused before a byte is read
        Assert.False((await SaverOf(w).SaveAsync(w.Ben.Who.Id, new MemoryStream(part), "x.bin", "../../x", Ct)).Ok);
        Assert.Equal(2L, await w.Db.ScalarAsync<long>("select count(*) from files"));
        Assert.Equal(2, w.Kept().Length);
        Assert.Empty(w.Temps());
        Assert.Equal(2, seen.Saved.Count);
    }

    private sealed class Seen : IFileObserver
    {
        public List<Guid> Saved { get; } = [];
        public List<Guid> Removed { get; } = [];
        public ValueTask SavedAsync(StoredFile file, string path, CancellationToken ct) { Saved.Add(file.Id); Assert.True(File.Exists(path)); return ValueTask.CompletedTask; }
        public ValueTask RemovedAsync(Guid id, CancellationToken ct) { Removed.Add(id); return ValueTask.CompletedTask; }
    }

    [Fact]
    public async Task The_upkeep_removes_files_no_row_knows_once_they_are_old_and_temporary_files_left_by_a_crash_and_nothing_else()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "kept"u8.ToArray(), "k.txt");
        var kept = await w.LastFileAsync();
        var disk = new FileDisk(w.Data);
        var stray = Guid.NewGuid();
        Directory.CreateDirectory(Path.GetDirectoryName(disk.PathOf(stray))!);
        await File.WriteAllBytesAsync(disk.PathOf(stray), "nobody's"u8.ToArray(), Ct);
        var foreign = Path.Combine(disk.Root, "readme.txt");                  // not one of ours: a name that is no id
        await File.WriteAllTextAsync(foreign, "not ours", Ct);
        var oldTemp = Path.Combine(disk.TempFolder, "left-by-a-crash");
        Directory.CreateDirectory(disk.TempFolder);
        await File.WriteAllTextAsync(oldTemp, "x", Ct);
        File.SetLastWriteTimeUtc(oldTemp, DateTime.UtcNow.AddHours(-7));
        var freshTemp = Path.Combine(disk.TempFolder, "running-now");
        await File.WriteAllTextAsync(freshTemp, "x", Ct);

        var worker = w.Kit.App.Services.GetServices<IHostedService>().OfType<FilePurgeWorker>().Single();
        var first = await worker.RunOnceAsync(Ct);
        Assert.Equal((0, 0, 1), first);                                       // a new stray may be an upload between the move and the row: it stays; the old temporary file goes
        Assert.True(File.Exists(disk.PathOf(stray)) && File.Exists(oldTemp) == false && File.Exists(freshTemp));
        File.SetLastWriteTimeUtc(disk.PathOf(stray), DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow.AddDays(-2));
        var second = await worker.RunOnceAsync(Ct);
        Assert.Equal((0, 1, 0), second);
        Assert.False(File.Exists(disk.PathOf(stray)));
        Assert.True(File.Exists(disk.PathOf(kept)));                          // a file with a row is never swept, however old
        Assert.True(File.Exists(foreign));                                    // a file that is not named like ours is not ours to remove
    }

    // ---- the link and the public door ----

    [Fact]
    public async Task A_link_asks_Really_on_the_same_page_and_a_wrong_input_is_refused_before_it_is_asked()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "hello"u8.ToArray(), "hello.txt");
        var id = await w.LastFileAsync();
        await w.Db.ExecAsync("update sessions set confirmed_at = null");                        // nothing decides on the sign-in time (AUTH-15)
        // not pressed: the same page asks "Really?" (no detour, no confirm page), nothing is made
        var asked = await w.Kit.SendFormAsync($"/files/{id}/share", w.Ann.Who, ("days", "7"));
        Assert.True(StartAppKit.IsReally(asked.Response, asked.Html));
        Assert.Null(asked.Response.Headers.Location);
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
        // a wrong input is refused at its field first, without asking "Really?"
        foreach (var (days, max) in new[] { ("0", ""), ("91", ""), ("x", ""), ("7", "0"), ("7", "10001"), ("7", "x") })
        {
            var bad = await w.Kit.SendFormAsync($"/files/{id}/share", w.Ann.Who, ("days", days), ("max", max));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Response.StatusCode);
        }
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
        // the press of "Really?" runs the step at once: the link is made and its address is in the answer
        var made = await w.Kit.PressReallyAsync(w.Ann.Who, asked.Html);
        Assert.Equal(HttpStatusCode.OK, made.Response.StatusCode);
        Assert.True(TokenPattern().Match(made.Html).Success, "the page shows the address once");
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
        // through the form of the page, with its own press, a second one is made without any question
        var token = await w.LinkAsync(w.Ann, id);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
        Assert.Equal(2L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
    }

    [Fact]
    public async Task The_button_of_the_share_form_is_the_confirmation_one_press_makes_the_link()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "hello"u8.ToArray(), "hello.txt");
        var id = await w.LastFileAsync();
        await w.Db.ExecAsync("update sessions set confirmed_at = null");
        Assert.Contains("name=\"_confirms\" value=\"files.share\"", (await w.Kit.VisitAsync($"/files/{id}/share", w.Ann.Who)).Html);
        var made = await w.Kit.SendFormAsync($"/files/{id}/share", w.Ann.Who, ("days", "7"), ("_confirms", "files.share"));
        Assert.Equal(HttpStatusCode.OK, made.Response.StatusCode);                            // the answer shows the address once, no detour
        Assert.Equal(1L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
    }

    [Fact]
    public async Task The_token_is_shown_once_stored_only_as_a_hash_and_never_written_to_the_history_or_any_column()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "hello"u8.ToArray(), "hello.txt");
        var id = await w.LastFileAsync();
        var token = await w.LinkAsync(w.Ann, id, days: 3, max: 5);
        var hash = await w.Db.ScalarAsync<byte[]>("select token_hash from file_links");
        Assert.Equal(FileRules.HashOf(token), hash);
        Assert.Equal(32, hash.Length);
        // the token is in no text column of any table of the database
        var tables = await w.Db.Data.QueryAsync("select table_name from information_schema.tables where table_schema = current_schema() and table_type = 'BASE TABLE'", r => r.GetString(0), Ct);
        foreach (var table in tables)
        {
            var dump = await w.Db.ScalarAsync<string>($"select coalesce(string_agg(t::text, ' '), '') from {table} t");
            Assert.DoesNotContain(token, dump);
            if (table != "file_links") Assert.DoesNotContain(Convert.ToHexString(hash).ToLowerInvariant(), dump.Replace("\\x", ""), StringComparison.Ordinal);   // nowhere else, the history least, is even the hash
        }
        // the page of the file shows the link without its address, and the page does not show the token again
        var (_, share) = await w.Kit.VisitAsync($"/files/{id}/share", w.Ann.Who);
        Assert.DoesNotContain(token, share);
        Assert.Contains("0 of 5 downloads", share);
        // the history says the link was made, for which file and how long, never the token
        var line = await w.Db.ScalarAsync<string>("select event || ' ' || detail from account_audit where event = 'file.link.created'");
        Assert.Equal($"file.link.created file={id:N} days=3 max=5", line);
    }

    [Fact]
    public async Task The_public_door_gives_the_one_file_of_the_link_to_anybody_as_a_download()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "the file of the link"u8.ToArray(), "one.txt");
        var one = await w.LastFileAsync();
        await w.UploadAsync(w.Ann, "another file of ann"u8.ToArray(), "two.txt");
        var token = await w.LinkAsync(w.Ann, one);
        // nobody signed in, no origin, a plain GET
        var r = await w.GetAsync("/f/" + token);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("the file of the link", await r.Content.ReadAsStringAsync(Ct));
        Assert.Equal("attachment", r.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("one.txt", r.Content.Headers.ContentDisposition!.FileName?.Trim('"'));
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("sandbox", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-referrer", r.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("no-store", r.Headers.CacheControl!.ToString());
        Assert.False(r.Headers.Contains("Set-Cookie"));      // no session is made or read
        Assert.Equal(1, await w.Db.ScalarAsync<int>("select downloads from file_links"));
        // inline is not offered at the public door, a picture too is a download
        await w.UploadAsync(w.Ann, Png, "p.png", "image/png");
        var png = await w.LinkAsync(w.Ann, await w.LastFileAsync());
        Assert.Equal("attachment", (await w.GetAsync($"/f/{png}?inline=1")).Content.Headers.ContentDisposition!.DispositionType);
        // the address holds the token and nothing more: no other file, no id, no path
        foreach (var path in new[] { $"/f/{token}/two.txt", "/f/", "/f"})
            Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync($"/f/{one}")).StatusCode);       // a file id is no token
        // it opens a file of its person only: a link row for Ann's file can never name Ben's
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from file_links l join files f on f.id = l.file_id where f.user_id <> l.user_id"));
    }

    [Fact]
    public async Task Unknown_expired_revoked_used_up_and_orphaned_links_are_one_and_the_same_not_found()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "x"u8.ToArray(), "x.txt");
        var file = await w.LastFileAsync();
        var gone = await w.LinkAsync(w.Ann, file, days: 1);
        var revoked = await w.LinkAsync(w.Ann, file);
        var once = await w.LinkAsync(w.Ann, file, max: 1);
        var blocked = await w.LinkAsync(w.Ann, file);
        var live = await w.LinkAsync(w.Ann, file);

        var unknown = await w.GetAsync("/f/" + new string('A', 43));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var body = await unknown.Content.ReadAsStringAsync(Ct);
        async Task Same(string token, string why)
        {
            var r = await w.GetAsync("/f/" + token);
            Assert.True(r.StatusCode == HttpStatusCode.NotFound, why);
            Assert.Equal(body, await r.Content.ReadAsStringAsync(Ct));       // the same page, so the door cannot be asked why
            Assert.Equal(unknown.Headers.GetValues("Content-Security-Policy"), r.Headers.GetValues("Content-Security-Policy"));
        }

        // used up: the limit holds at the statement, the second request is a miss
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync("/f/" + once)).StatusCode);
        await Same(once, "the limit is used up");
        // revoked, through the page of the person
        var id = await w.Db.ScalarAsync<Guid>("select id from file_links where token_hash = $1", FileRules.HashOf(revoked));
        var take = await w.Kit.SendFormAsync($"/files/links/{id}/revoke", w.Ann.Who);
        Assert.Equal(HttpStatusCode.SeeOther, take.Response.StatusCode);
        await Same(revoked, "revoked");
        // a person who is blocked has no link that works
        await w.Db.ExecAsync("update users set state = 'blocked' where id = $1", w.Ann.Id);
        await Same(blocked, "its person is blocked");
        await Same(live, "its person is blocked too");
        await w.Db.ExecAsync("update users set state = 'active' where id = $1", w.Ann.Id);
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync("/f/" + live)).StatusCode);
        // expired: the clock moves past the day
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        await Same(gone, "expired");
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync("/f/" + live)).StatusCode);      // the seven-day ones still work
        // a deleted file
        await w.Kit.SendFormAsync($"/files/{file}/delete", w.Ann.Who);
        await Same(live, "its file is deleted");
        // a token that is no token: not even asked of the database
        await Same("short", "a wrong shape");
        await Same(new string('!', 43), "a wrong alphabet");
    }

    [Fact]
    public async Task A_limit_of_downloads_holds_when_requests_come_together()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "x"u8.ToArray(), "x.txt");
        var token = await w.LinkAsync(w.Ann, await w.LastFileAsync(), max: 3);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => w.GetAsync("/f/" + token)));
        Assert.Equal(3, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(5, results.Count(r => r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests));
        Assert.Equal(3, await w.Db.ScalarAsync<int>("select downloads from file_links"));
    }

    [Fact]
    public async Task Guessing_is_slow_ten_misses_a_minute_and_sixty_requests_and_then_the_door_says_wait_and_an_owners_real_link_is_not_in_the_way()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "x"u8.ToArray(), "x.txt");
        var token = await w.LinkAsync(w.Ann, await w.LastFileAsync());
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++) codes.Add((await w.GetAsync("/f/" + new string((char)('A' + i), 43))).StatusCode);
        Assert.Equal(Enumerable.Repeat(HttpStatusCode.NotFound, 10).Concat(Enumerable.Repeat(HttpStatusCode.TooManyRequests, 2)), codes);
        var slow = await w.GetAsync("/f/" + new string('Z', 43));
        Assert.True(int.Parse(slow.Headers.GetValues("Retry-After").Single()) is > 0 and <= 60);
        // the real link still opens (a hit never counts as a miss), until the sixty requests of the minute are used
        Assert.Equal(HttpStatusCode.OK, (await w.GetAsync("/f/" + token)).StatusCode);
        w.Kit.Accounts.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync("/f/" + new string('B', 43))).StatusCode);      // a new minute, a new budget
        for (var i = 0; i < 70; i++) await w.GetAsync("/f/" + token);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.GetAsync("/f/" + token)).StatusCode);
    }

    [Fact]
    public async Task A_link_is_taken_back_with_a_line_in_the_history_that_has_the_file_and_not_the_token_and_a_file_holds_twenty_live_links_at_most()
    {
        await using var w = await World.CreateAsync();
        await w.UploadAsync(w.Ann, "x"u8.ToArray(), "x.txt");
        var file = await w.LastFileAsync();
        var token = await w.LinkAsync(w.Ann, file);
        var link = await w.Db.ScalarAsync<Guid>("select id from file_links");
        var (ask, question) = await w.Kit.VisitAsync($"/files/links/{link}/revoke", w.Ann.Who);
        Assert.Equal(HttpStatusCode.OK, ask.StatusCode);
        Assert.Contains("Take this link back?", question);
        var done = await w.Kit.SendFormAsync($"/files/links/{link}/revoke", w.Ann.Who);
        Assert.Equal($"/files/{file}/share", StartAppKit.Location(done.Response));
        Assert.Equal("files.revoked", Hint(done.Response));
        Assert.Equal(HttpStatusCode.NotFound, (await w.GetAsync("/f/" + token)).StatusCode);
        Assert.Equal($"file.link.revoked file={file:N}", await w.Db.ScalarAsync<string>("select event || ' ' || detail from account_audit where event = 'file.link.revoked'"));
        Assert.DoesNotContain(token, await w.Db.ScalarAsync<string>("select string_agg(event || coalesce(detail, ''), ' ') from account_audit"));
        // taken back twice is "not found"
        Assert.Equal(HttpStatusCode.NotFound, (await w.Kit.SendFormAsync($"/files/links/{link}/revoke", w.Ann.Who)).Response.StatusCode);
        // twenty live links; the twenty-first is refused at its field of the page
        for (var i = 0; i < FileRules.MaxLinksPerFile; i++) await w.LinkAsync(w.Ann, file);
        var more = await w.Kit.SendFormAsync($"/files/{file}/share", w.Ann.Who, ("days", "7"), ("_confirms", "files.share"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, more.Response.StatusCode);
        Assert.Equal(FileRules.MaxLinksPerFile + 1L, await w.Db.ScalarAsync<long>("select count(*) from file_links"));
    }

    // ---- the pages, the settings, the doors and the options ----

    [Fact]
    public async Task The_page_of_the_files_shows_the_space_the_upload_and_the_rows_and_the_account_has_a_card_with_the_space()
    {
        await using var w = await World.CreateAsync(maxMb: 5, quotaMb: 100);
        await w.UploadAsync(w.Ann, new byte[2 << 20], "two-mb.bin", "application/octet-stream");
        var (page, html) = await w.Kit.VisitAsync("/files", w.Ann.Who);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("two-mb.bin", html);
        Assert.Contains("2 of 100 MB", html);
        Assert.Contains("action=\"/files/upload\"", html);
        Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=)", html);       // no inline script; the file input is a real input
        var (_, account) = await w.Kit.VisitAsync("/account", w.Ann.Who);
        Assert.Contains("2 of 100 MB", account);
        Assert.Contains("Open files", account);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.VisitAsync("/files", null)).Response.StatusCode is HttpStatusCode.SeeOther ? HttpStatusCode.Unauthorized : (await w.Kit.VisitAsync("/files", null)).Response.StatusCode);
    }

    [Fact]
    public async Task The_installation_settings_take_the_two_limits_and_refuse_what_is_no_number_in_range()
    {
        await using var w = await World.CreateAsync();
        var admin = await w.Kit.AddRealPersonAsync("root", "admin");
        var save = (string max, string quota) => w.Kit.SendFormAsync("/settings/installation", admin.Who, ("proxies", ""), ("site", ""), ("zone", ""), ("files_max", max), ("files_quota", quota));
        var (ok, _) = await save("7", "300");
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("7", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'files.max_mb'"));
        Assert.Equal("300", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'files.quota_mb'"));
        var (_, page) = await w.Kit.VisitAsync("/settings/installation", admin.Who);
        Assert.Contains("Largest file (MB)", page);
        Assert.Contains("value=\"300\"", page);
        foreach (var (max, quota) in new[] { ("0", "300"), ("1025", "300"), ("x", "300"), ("7", "1048577"), ("7", "-1"), ("1e3", "300") })
        {
            var (bad, html) = await save(max, quota);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
            Assert.Contains("whole number", html);
        }
        Assert.Equal("7", await w.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'files.max_mb'"));       // a refused form changes nothing
        // empty takes them back to the defaults
        await save("", "");
        Assert.Equal(0L, await w.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'files.%'"));
        // the next upload uses them: the largest file is cut to the space
        await w.Db.ExecAsync("insert into instance_settings (key, value) values ('files.max_mb', '50'), ('files.quota_mb', '1')");
        Assert.Equal("files.err_too_large", Hint(await w.UploadAsync(w.Ann, new byte[(1 << 20) + 5], "a.bin")));
    }

    [Fact]
    public async Task The_part_is_there_only_for_an_app_that_sets_it_and_the_public_door_only_with_share()
    {
        await using (var off = await World.CreateAsync(options: o => o with { Files = null }))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await off.Kit.VisitAsync("/files", off.Ann.Who)).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.SendAsync(off.Upload(off.Ann.Who, off.Ann.Who.FormToken, "x"u8.ToArray()))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.GetAsync($"/files/{Guid.NewGuid()}", off.Ann)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.GetAsync("/f/" + new string('A', 43))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.Kit.VisitAsync("/files/" + Guid.NewGuid() + "/share", off.Ann.Who)).Response.StatusCode);
            Assert.DoesNotContain(off.Kit.App.Services.GetServices<IHostedService>(), s => s is FilePurgeWorker);
            Assert.DoesNotContain(RawDoors.Of(off.Kit.App.Services.GetRequiredService<BaseAppOptions>()), d => d.Path.StartsWith("/f"));
            var rules = off.Kit.App.Services.GetRequiredService<Base.Web.Settings.SettingRules>();
            Assert.Null(rules.Find(Base.Web.Settings.SettingScope.Instance, "files.max_mb"));
            Assert.DoesNotContain("Open files", (await off.Kit.VisitAsync("/account", off.Ann.Who)).Html);
        }
        await using var inside = await World.CreateAsync(options: o => o with { Files = new FilesOptions(Share: false) });
        await inside.UploadAsync(inside.Ann, "x"u8.ToArray(), "x.txt");
        var id = await inside.LastFileAsync();
        Assert.Equal(HttpStatusCode.OK, (await inside.GetAsync($"/files/{id}", inside.Ann)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await inside.GetAsync("/f/" + new string('A', 43))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await inside.Kit.VisitAsync($"/files/{id}/share", inside.Ann.Who)).Response.StatusCode);
        var (_, list) = await inside.Kit.VisitAsync("/files", inside.Ann.Who);
        Assert.DoesNotContain("/share", list);
        Assert.DoesNotContain("/files/links/", list);
    }

    [Fact]
    public async Task The_doors_of_the_part_are_exactly_the_list_of_raw_doors_with_their_proofs()
    {
        await using var w = await World.CreateAsync();
        var options = w.Kit.App.Services.GetRequiredService<BaseAppOptions>();
        var mapped = w.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/f/", StringComparison.Ordinal) || e.RoutePattern.RawText == "/files/upload" || e.RoutePattern.RawText == "/files/{id:guid}" || e.RoutePattern.RawText == "/files/{id:guid}/thumb")
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => m + " " + e.RoutePattern.RawText)).Order().ToArray();
        var listed = RawDoors.Files(options.Files!).Select(d => d.Method + " " + d.Path).Order().ToArray();
        Assert.Equal(listed, mapped);
        Assert.Equal(["GET /f/{token}", "GET /files/{id:guid}", "GET /files/{id:guid}/thumb", "POST /files/upload"], listed);
        Assert.Equal(DoorProof.Link, RawDoors.Files(options.Files!).Single(d => d.Path == FilePaths.PublicPattern).Proof);
        Assert.Equal(DoorProof.Session, RawDoors.Files(options.Files!).Single(d => d.Path == FilePaths.Upload).Proof);
        Assert.Equal(RawDoors.Files(options.Files!), RawDoors.Of(options).Where(d => d.Path is "/files/upload" or "/files/{id:guid}" or "/files/{id:guid}/thumb" or "/f/{token}"));
        // an app cannot declare one of them as its own
        Assert.Throws<InvalidOperationException>(() => RawDoors.Check(options with { RawDoors = [new RawDoor("GET", "/f/{code}", DoorProof.None)] }));
        Assert.Throws<InvalidOperationException>(() => RawDoors.Check(options with { RawDoors = [new RawDoor("POST", "/files/upload", DoorProof.None)] }));
    }
}
