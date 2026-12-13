using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The old address of the suggestions: they are a section of the first tab now (user test C5), so it leads there.</summary>
[Page("/protection/suggestions", "protection.read")]
public sealed class ProtectionSuggestionsPage : Page
{
    public override ValueTask Load(PageContext c) { c.Redirect("/protection#suggestions"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}

/// <summary>
/// The addresses that hit a rule that only suggests (the rating's last result, kept in memory: nothing is stored about a client), as the section "Vorschläge" under the blocks. Each row leads to the form to block it, filled with what the rule saw and the length the rule has. Nothing is blocked here; the person decides. At
/// most as many rows as the rating keeps (MaxNewPerRun and the counters' own bound), so the section is bounded without a cursor.
/// </summary>
internal sealed class SuggestionsSection(SuggestionsData data, bool canWrite)
{
    private static void Rules(ref Html h, SuggestionView s)
    {
        for (var i = 0; i < s.Hits.Count; i++) { if (i > 0) h.Text(", "); h.T("pr.name." + s.Hits[i].Rule); }
    }

    private static void What(ref Html h, SuggestionView s)
    {
        for (var i = 0; i < s.Hits.Count; i++) { if (i > 0) h.Text(" · "); ProtectionWords.Hit(ref h, s.Hits[i].Rule, s.Hits[i].A, s.Hits[i].B); }
    }

    /// <summary>The block form, filled: the address, the sentence of the hits (in the reader's language: it is a manual block, the text is the person's own), and the length of the first rule.</summary>
    private string BlockAddress(TextSet texts, SuggestionView s)
    {
        var minutes = data.Actions.FirstOrDefault(a => a.Rule == s.Hits[0].Rule)?.BlockMinutes ?? 60;
        return "/protection/blocks/new?address=" + Uri.EscapeDataString(s.Address) + "&reason=" + Uri.EscapeDataString(string.Join("; ", s.Hits.Select(x => ProtectionWords.Sentence(texts, x.Rule, x.A, x.B)))) + "&minutes=" + minutes;
    }

    private void Buttons(ref Html h, SuggestionView s)
    {
        if (!canWrite || s.Hits.Count == 0) return;
        h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Set(Attr.Href, BlockAddress(h.Texts, s)); h.T("prot.block"); h.Close(Tag.A);
    }

    public IComponent Section() => data.Items.Count == 0
        ? new PageSection("suggestions", null, null, new El(Tag.P, new T("pr.sug.none")).Class("muted"))        // nothing to decide: one line, no note, no empty picture
        : Full();

    private IComponent Full() => new PageSection("suggestions", "pr.tab.suggest", null,
        new El(Tag.P, new T("pr.sug.note")).Class("pr-note"),
        new Table<SuggestionView>(data.Items, [
            new("prot.address", static (ref Html h, SuggestionView s) => ProtectionWords.Address(ref h, s.Address, s.Country)),
            new("pr.col.rule", static (ref Html h, SuggestionView s) => Rules(ref h, s)) { From = ColumnFrom.M, PhoneHide = true },
            new("pr.col.what", static (ref Html h, SuggestionView s) => What(ref h, s)),
        ], "pr.sug.none")
        {
            LabelKey = "pr.tab.suggest",
            Empty = new EmptyState(Ic.CheckCircle, "pr.sug.none", "pr.sug.none_text"),
            Actions = Buttons,
        });
}
