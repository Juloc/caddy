using System.Buffers;
using System.Net;
using System.Text;
using Base.Ui;
using Caddy.Apps;
using Caddy.Dns;
using Caddy.Pages;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Tests;

/// <summary>The words of the two history timelines (the routes' and a domain's DNS changes) in both languages: the base writes the pieces of a title and of the line under it (<c>TitleParts</c>, <c>MetaParts</c>).</summary>
public class HistoryTimelineWordsTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly);
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 5, 7, TimeSpan.Zero);

    private static string Write(string language, IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Sets[language]);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string Titles(string html) => string.Join("|", System.Text.RegularExpressions.Regex.Matches(html, "<strong>(.*?)</strong>").Select(m => WebUtility.HtmlDecode(Strip(m.Groups[1].Value))));

    private static string Metas(string html) => string.Join("|", System.Text.RegularExpressions.Regex.Matches(html, "class=\"timeline-meta\">(.*?)</div>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)));

    private static string Strip(string s) => System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");

    private static Revision Rev(string reason = "", string state = "applied", string kind = "apply", string actor = "Test <Admin>", params Change[] changes) =>
        new(Guid.CreateVersion7(), At, null, actor, reason, kind, null, state, null, null, "d", At, changes);

    [Fact]
    public void A_revisions_title_and_its_line_are_said_in_both_languages_with_the_data_encoded()
    {
        var one = new Change("route.added", "wiki.example.com", [], null, null, "host:80");
        var two = new Change("route.removed", "b.example.com", []);
        Revision[] revisions =
        [
            Rev("Moved the wiki"), Rev(changes: one), Rev(changes: [one, two]), Rev(kind: "back_to"), Rev(kind: "future_kind", state: "rolled_back"),
        ];
        var live = revisions[0].Id;
        var en = Write("en", new RevisionHistory("rt.history", revisions, live, false));
        var de = Write("de", new RevisionHistory("rt.history", revisions, live, false));
        Assert.Equal("Moved the wiki|wiki.example.com|2 changes|Back to an earlier state|future_kind", Titles(en));
        Assert.Equal("Moved the wiki|wiki.example.com|2 Änderungen|Zurück zu einem früheren Stand|future_kind", Titles(de));
        Assert.Equal("Test <Admin> · Applied · Running now|Test <Admin> · Applied|Test <Admin> · Applied|Test <Admin> · Applied|Test <Admin> · Rolled back", Metas(en));
        Assert.Equal("Test <Admin> · Angewendet · Läuft jetzt|Test <Admin> · Angewendet|Test <Admin> · Angewendet|Test <Admin> · Angewendet|Test <Admin> · Zurückgerollt", Metas(de));
        Assert.DoesNotContain("<Admin>", en);                                                          // data is encoded, not written as markup
    }

    [Fact]
    public void A_dns_change_of_several_records_joins_its_words_and_the_line_names_who_how_and_the_result()
    {
        var one = new DnsChange("dns.created", "note", "TXT", null, "hello");
        var gone = new DnsChange("dns.deleted", "old", "A", "203.0.113.9", null);
        DnsChangeRow Row(string kind, string result, params DnsChange[] changes) =>
            new(Guid.NewGuid(), At, "Test Admin", null, "example.com", kind, [], changes, result, null, null, false);
        DnsChangeRow[] rows = [Row("change", "applied", one), Row("change", "partial", one, gone), Row("undo", "applied")];
        var en = Write("en", new ChangeTimeline(Guid.NewGuid(), rows, false, At));
        var de = Write("de", new ChangeTimeline(Guid.NewGuid(), rows, false, At));
        Assert.Equal("New TXT record note.example.com: hello|New TXT record note.example.com: hello · A record old.example.com (203.0.113.9) is deleted|—", Titles(en));
        Assert.Equal("Neuer TXT-Eintrag note.example.com: hello|Neuer TXT-Eintrag note.example.com: hello · A-Eintrag old.example.com (203.0.113.9) wird gelöscht|—", Titles(de));
        Assert.Equal("Test Admin · Change|Test Admin · Change · partly|Test Admin · Undo", Metas(en));
        Assert.Equal("Test Admin · Änderung|Test Admin · Änderung · teilweise|Test Admin · Rückgängig", Metas(de));
    }
}
