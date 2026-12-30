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
/// The addresses that hit a rule that only suggests (the rating's last result, kept in memory: nothing is stored about a client), as the section "Vorschläge" under the blocks. Each row leads to the form to block it, filled with what the rule saw and the length the rule has. Nothing is blocked here; the person decides. Shown only when there are some. At
/// most as many rows as the rating keeps (MaxNewPerRun and the counters' own bound), so the section is bounded without a cursor.
/// </summary>
internal sealed class SuggestionsSection(SuggestionsData data, bool canWrite)
{
    private static void Rules(ref Html h, SuggestionView s)
    {
        new CutText(new Markup((ref Html w) =>
        {
            for (var i = 0; i < s.Hits.Count; i++) { if (i > 0) w.Text(", "); w.T("pr.name." + s.Hits[i].Rule); }
        })).Write(ref h);
    }

    private static void What(ref Html h, SuggestionView s)
    {
        new CutText(new Markup((ref Html w) =>
        {
            for (var i = 0; i < s.Hits.Count; i++) { if (i > 0) w.Text(" · "); ProtectionWords.Hit(ref w, s.Hits[i].Rule, s.Hits[i].A, s.Hits[i].B); }
        })).Write(ref h);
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
        new LinkButton(BlockAddress(h.Texts, s), "prot.block", ButtonKind.Neutral) { IconName = Ic.Shield, Mini = true }.Write(ref h);
    }

    public IComponent Section() => new PageSection("suggestions", "pr.tab.suggest", null,
        new Muted("pr.sug.note"),
        new Table<SuggestionView>(data.Items, [
            new("prot.address", static (ref Html h, SuggestionView s) => ProtectionWords.Flagged(ref h, s.Address, s.Country)) { Width = ColumnWidth.Address },
            new("pr.col.rule", static (ref Html h, SuggestionView s) => Rules(ref h, s)) { Width = ColumnWidth.Medium, From = ColumnFrom.M, PhoneHide = true },
            new("pr.col.what", static (ref Html h, SuggestionView s) => What(ref h, s)),
        ], "pr.sug.none")
        {
            LabelKey = "pr.tab.suggest",
            Explorer = true,
            Key = "pr-suggest",
            OneLineRows = true,
            SideBySide = true,
            ActionsWidth = ActionsWidth.Keys,
            Actions = Buttons,
            ShowActionsOnPhone = true,
        });
}
