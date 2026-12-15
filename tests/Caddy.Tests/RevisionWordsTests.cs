using Base.Ui;
using Caddy.Apps;
using Caddy.Live;
using Caddy.Pages;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The reason and the actor of a revision in the reader's language (I18N-01): data the app stores, the English sentences it stored before, and a person's own words.</summary>
public class RevisionWordsTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly);
    private static readonly Guid G = Guid.NewGuid();
    private static readonly Dictionary<Guid, string> Names = new() { [G] = "pages" };

    private static string Say(string language, string stored) => RevisionWords.Reason(Sets[language], stored);

    [Fact]
    public void What_an_app_asked_for_is_said_in_both_languages()
    {
        var stored = AppApplyPlan.Reason([new("added", G, "site-x.example.com", false), new("changed", G, "p.example.com", true), new("removed", G, "old.example.com", false), new("switched_off", G, "off.example.com", false)], Names);
        Assert.Equal("Asked for by pages: site-x.example.com (public); Asked for by pages: p.example.com (sign-in required); Removed for pages: old.example.com; Switched off for pages: off.example.com", Say("en", stored));
        Assert.Equal("Angefragt von pages: site-x.example.com (öffentlich); Angefragt von pages: p.example.com (Anmeldung nötig); Entfernt für pages: old.example.com; Ausgeschaltet für pages: off.example.com", Say("de", stored));
    }

    [Fact]
    public void A_route_an_app_took_over_is_said_as_taken_over_by_the_app()
    {
        var stored = AppApplyPlan.Reason([new("adopted", G, "todo.example.com", false)], Names);
        Assert.Equal("Taken over by pages: todo.example.com", Say("en", stored));
        Assert.Equal("Übernommen von pages: todo.example.com", Say("de", stored));
    }

    [Fact]
    public void More_than_five_things_are_a_count_with_its_plural()
    {
        string Stored(int n) => AppApplyPlan.Reason([.. Enumerable.Range(0, n).Select(i => new PlanItem("added", G, $"s{i}.example.com", false))], Names);
        Assert.EndsWith("; and 2 more", Say("en", Stored(7)));
        Assert.EndsWith("; und 2 weitere", Say("de", Stored(7)));
        Assert.EndsWith("; and 1 more", Say("en", Stored(6)));
        Assert.EndsWith("; und 1 weitere", Say("de", Stored(6)));
        Assert.DoesNotContain("more", Say("en", Stored(5)));
    }

    [Theory]
    [InlineData("asked for by pages: site-x.example.com (public)", "Angefragt von pages: site-x.example.com (öffentlich)")]
    [InlineData("asked for by pages: p.example.com (protected)", "Angefragt von pages: p.example.com (Anmeldung nötig)")]
    [InlineData("removed for pages: old.example.com", "Entfernt für pages: old.example.com")]
    [InlineData("switched off for pages: off.example.com; and 3 more", "Ausgeschaltet für pages: off.example.com; und 3 weitere")]
    [InlineData("asked for by pages: a.example.com (public); removed for pages: b.example.com", "Angefragt von pages: a.example.com (öffentlich); Entfernt für pages: b.example.com")]
    [InlineData("New data of the block lists or countries", "Neue Daten der Sperrlisten oder Länder")]
    public void A_revision_stored_with_the_old_english_sentence_is_said_in_german_too(string old, string german) => Assert.Equal(german, Say("de", old));

    [Fact]
    public void An_old_sentence_is_the_same_in_english_and_a_persons_own_words_and_a_cut_text_stay_as_they_are()
    {
        Assert.Equal("Asked for by pages: site-x.example.com (public)", Say("en", "asked for by pages: site-x.example.com (public)"));
        Assert.Equal("Moved the blog", Say("de", "Moved the blog"));
        Assert.Equal("asked for by pages: a.example.com (public); asked for by pa", Say("de", "asked for by pages: a.example.com (public); asked for by pa"));   // an old text the 500-character cut left half
        Assert.Equal("asked for by me", Say("de", "asked for by me"));
    }

    [Fact]
    public void The_block_lists_apply_has_its_words_for_reason_and_actor_in_both_languages()
    {
        Assert.Equal("Neue Daten der Sperrlisten oder Länder", Say("de", RevisionReason.Code(RevisionReason.Shield)));
        Assert.Equal("New data of the block lists or countries", Say("en", RevisionReason.Code(RevisionReason.Shield)));
        Assert.Equal("Sperrlisten (automatisch)", RevisionWords.Actor(Sets["de"], RevisionReason.Code(RevisionReason.Shield)));
        Assert.Equal("Block lists (automatic)", RevisionWords.Actor(Sets["en"], "Block lists (automatic)"));                  // an old row
        Assert.Equal("Sperrlisten (automatisch)", RevisionWords.Actor(Sets["de"], "Block lists (automatic)"));
        Assert.Equal("Alex", RevisionWords.Actor(Sets["de"], "Alex"));
        Assert.Equal("pages (App)", RevisionWords.Actor(Sets["de"], "pages (App)"));
    }

    [Fact]
    public void A_code_the_texts_do_not_know_and_broken_data_never_throw()
    {
        Assert.Equal("future_thing", Say("de", RevisionReason.Code("future_thing")));
        Assert.Equal("", Say("de", RevisionReason.Mark + "{not json"));
        Assert.Equal("", Say("de", RevisionReason.Mark + "{}"));
    }

    [Fact]
    public void The_feed_of_the_overview_says_the_reason_and_the_actor_in_the_language_of_the_reader()
    {
        var r = new Revision(Guid.NewGuid(), DateTimeOffset.UtcNow, null, RevisionReason.Code(RevisionReason.Shield), AppApplyPlan.Reason([new("added", G, "site-x.example.com", true)], Names), "app", null, "applied", null, null, "", null);
        Assert.StartsWith("Angefragt von pages: site-x.example.com (Anmeldung nötig)", LiveRowsTests.Text(RevisionFeed.Item(Sets["de"], r).Title));
        Assert.StartsWith("Block lists (automatic) · ", LiveRowsTests.Text(RevisionFeed.Item(Sets["en"], r).Sub));
    }
}
