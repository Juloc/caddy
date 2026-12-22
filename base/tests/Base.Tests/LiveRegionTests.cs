using System.Buffers;
using System.Text;
using Base.Ui;
using Base.Web;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>A region that follows the live stream: the state at load is the page, the element carries only checked addresses, and a page's feed and regions share one connection (stream.js).</summary>
public class LiveRegionTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Catalogue).Assembly);

    private static string Render(IComponent c, PageUses? uses = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real["en"], "tok", null, uses);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void A_region_is_the_state_at_load_inside_an_element_that_names_its_part_and_stream()
    {
        var uses = new PageUses();
        var html = Render(new LiveRegion("tiles", "/parts/tiles?x=1&y=2", "/api/live/overview", new Text("now <b>")), uses);
        Assert.Equal("<b-region class=\"live-region\" data-region=\"tiles\" data-src=\"/parts/tiles?x=1&amp;y=2\" data-stream=\"/api/live/overview\">now &lt;b&gt;</b-region>", html);
        Assert.Equal(["c/LiveRegion.js"], uses.Files);
        // without a stream it follows nothing: no script, no data
        var plain = new PageUses();
        Assert.Equal("<b-region class=\"live-region\">now</b-region>", Render(new LiveRegion("tiles", "/parts/tiles", null, new Text("now")), plain));
        Assert.Empty(plain.Files);
        // an address that is not of this server's kind, and a name that is not one, are mistakes of the code
        Assert.Throws<ArgumentException>(() => Render(new LiveRegion("tiles", "javascript:alert(1)", "/api/live/x")));
        Assert.Throws<ArgumentException>(() => Render(new LiveRegion("Tiles <1>", "/parts/tiles", "/api/live/x")));
    }

    [Fact]
    public void The_page_keeps_one_connection_per_stream_for_its_feed_and_its_regions()
    {
        var assets = new Assets(typeof(Page).Assembly);
        Assert.True(assets.Has("c/stream.js"));
        Assert.True(assets.Has("c/LiveRegion.js"));
        foreach (var file in new[] { "LiveFeed", "LiveRegion", "LiveLog", "Table" })
        {
            var js = new StreamReader(typeof(Page).Assembly.GetManifestResourceStream($"assets/c/{file}.js")!).ReadToEnd();
            Assert.Contains("from './stream.js'", js);
            Assert.DoesNotContain("new EventSource", js);          // only stream.js opens a connection
        }
    }

    [Fact]
    public void A_region_is_told_by_name_through_the_hub()
    {
        var hub = new LiveHub();
        using var sub = hub.Subscribe("t");
        hub.PublishRegion("t", "tiles");
        Assert.True(sub.Reader.TryRead(out var e));
        Assert.Equal(new LiveEvent("region", "tiles"), e);
        Assert.Throws<ArgumentException>(() => hub.PublishRegion("t", "Not A Name"));
    }

    [Fact]
    public void A_cell_of_a_live_table_is_told_through_the_hub_as_json_with_its_row_column_words_and_state()
    {
        // decision 446
        var hub = new LiveHub();
        using var sub = hub.Subscribe("t");
        hub.PublishCell("t", "abc\"1", "cpu", "12 %");
        hub.PublishCell("t", "abc", "state", "Läuft", "ok");
        Assert.True(sub.Reader.TryRead(out var a));
        Assert.Equal(new LiveEvent("cell", "{\"row\":\"abc\\u00221\",\"col\":\"cpu\",\"text\":\"12 %\"}"), a);
        Assert.True(sub.Reader.TryRead(out var b));
        Assert.Contains("\"state\":\"ok\"", b.Data);
        Assert.Throws<ArgumentException>(() => hub.PublishCell("t", "a", "Not A Key", "x"));
        Assert.Throws<ArgumentException>(() => hub.PublishCell("t", "a", "cpu", "x", "red"));
        // decision 448: the app's own icon of the state, as StateTag(Icon = ...); only with a state
        hub.PublishCell("t", "abc", "health", "Nicht gesund", "blocked", "alert");
        Assert.True(sub.Reader.TryRead(out var c));
        Assert.EndsWith("\"state\":\"blocked\",\"icon\":\"alert\"}", c.Data);
        Assert.Throws<ArgumentException>(() => hub.PublishCell("t", "a", "cpu", "x", null, "alert"));
    }

    [Fact]
    public void The_list_of_a_live_table_is_told_as_a_mark_and_the_event_holds_no_id()
    {
        // decision 838
        var hub = new LiveHub();
        using var sub = hub.Subscribe("t");
        hub.PublishRows("t", ["secret-1", "secret-2"]);
        Assert.True(sub.Reader.TryRead(out var e));
        Assert.Equal("rows", e.Name);
        Assert.Equal(TableRows.Mark(["secret-2", "secret-1"]), e.Data);
        Assert.Matches("^[0-9a-f]{16}$", e.Data);
        Assert.DoesNotContain("secret", e.Data);
        Assert.Throws<ArgumentNullException>(() => hub.PublishRows("t", null!));
    }

    [Fact]
    public void The_mark_of_ids_ignores_order_and_repeats_and_tells_ab_c_from_a_bc()
    {
        Assert.Equal(TableRows.Mark(["a", "b", "c"]), TableRows.Mark(["c", "a", "b", "a"]));
        Assert.NotEqual(TableRows.Mark(["a", "bc"]), TableRows.Mark(["ab", "c"]));
        Assert.NotEqual(TableRows.Mark(["a"]), TableRows.Mark(["a", "b"]));
        // pinned (SHA-256 of 4-byte big-endian length + UTF-8 per sorted distinct id, first 8 bytes in hex), so a script or an app can compute the same
        Assert.Equal("b534ce16ac9c8b36", TableRows.Mark(["a", "bc"]));
        Assert.Equal("e3b0c44298fc1c14", TableRows.Mark([]));
        Assert.True(TableRows.IsMark(TableRows.Mark([])));
        Assert.NotEqual(TableRows.Mark([]), TableRows.Mark([""]));
    }

    [Fact]
    public void A_live_log_is_the_log_view_under_a_bar_and_names_its_stream_and_level_words_only_when_it_follows_one()
    {
        // decision 447
        var uses = new PageUses();
        LogLine[] lines = [new("warn", "disk <full>", "14:02:12")];
        var html = Render(new LiveLog("feed.pause", lines) { Stream = "/api/live/x", DownloadHref = "/x/log.txt" }, uses);
        Assert.StartsWith("<b-log class=\"panel livelog\" role=\"region\"", html);
        Assert.Contains("data-stream=\"/api/live/x\"", html);
        Assert.Contains("data-lwarn=\"warn\"", html);
        Assert.Contains("data-zone=\"", html);
        Assert.Contains("class=\"input log-search\"", html);
        Assert.Contains("<a class=\"btn sm quiet log-download\" href=\"/x/log.txt\" title=\"Download\" download>", html);
        Assert.Contains("<span class=\"ll-x\">disk &lt;full&gt;</span>", html);
        Assert.Equal(["c/LiveLog.js"], uses.Files);
        var plain = new PageUses();
        var still = Render(new LiveLog("feed.pause", lines), plain);
        Assert.StartsWith("<section class=\"panel livelog\"", still);
        Assert.DoesNotContain("log-search", still);
        Assert.Empty(plain.Files);
    }

    [Fact]
    public void A_log_line_is_told_through_the_hub_as_json()
    {
        var hub = new LiveHub();
        using var sub = hub.Subscribe("t");
        hub.PublishLog("t", "GET / 200", "14:02:15", "warn");
        Assert.True(sub.Reader.TryRead(out var e));
        Assert.Equal(new LiveEvent("log", "{\"t\":\"14:02:15\",\"text\":\"GET / 200\",\"level\":\"warn\"}"), e);
        Assert.Throws<ArgumentException>(() => hub.PublishLog("t", "x", null, "fatal"));
        // decision 448: the moment instead of a written time, in UTC; each log writes it in its person's zone
        hub.PublishLog("t", "up", new DateTimeOffset(2026, 12, 10, 15, 4, 5, TimeSpan.FromHours(1)), "info");
        Assert.True(sub.Reader.TryRead(out var m));
        Assert.Equal("{\"at\":\"2026-12-10T14:04:05.000Z\",\"text\":\"up\",\"level\":\"info\"}", m.Data);
    }

    [Fact]
    public void A_secret_shown_once_has_its_values_copy_and_a_download_written_by_the_server_and_refuses_a_bad_file_name()
    {
        // decision 460 (the recovery codes' look, public for JulOS's recovery key)
        var html = Render(new ShownOnceBox(["RK-<1>"], "recovery-key.txt", "App\nRK-<1>\n"));
        Assert.Contains("<div class=\"codes one\"><span>RK-&lt;1&gt;</span></div>", html);
        Assert.Contains("class=\"btn ghost rc-copy\"", html);
        Assert.Contains("download=\"recovery-key.txt\" href=\"data:text/plain;charset=utf-8,App%0ARK-%3C1%3E%0A\"", html);
        Assert.Throws<ArgumentException>(() => Render(new ShownOnceBox(["x"], "../x.txt", "x")));
    }
}
