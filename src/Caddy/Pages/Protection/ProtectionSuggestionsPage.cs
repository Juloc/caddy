using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The addresses that hit a rule that only suggests (the rating's last result, kept in memory: nothing is stored about a client). Each row leads to the form to block it, filled with what the rule saw and the length the rule has. Nothing is blocked here; the person decides. At
/// most as many rows as the rating keeps (MaxNewPerRun and the counters' own bound), so the page is bounded without a cursor.
/// </summary>
[Page("/protection/suggestions", "protection.read")]
public sealed class ProtectionSuggestionsPage(ReadSuggestions read) : Page
{
    private SuggestionsData _data = new([], []);
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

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
        var minutes = _data.Actions.FirstOrDefault(a => a.Rule == s.Hits[0].Rule)?.BlockMinutes ?? 60;
        return "/protection/blocks/new?address=" + Uri.EscapeDataString(s.Address) + "&reason=" + Uri.EscapeDataString(string.Join("; ", s.Hits.Select(x => ProtectionWords.Sentence(texts, x.Rule, x.A, x.B)))) + "&minutes=" + minutes;
    }

    private void Buttons(ref Html h, SuggestionView s)
    {
        if (!_canWrite || s.Hits.Count == 0) return;
        h.Open(Tag.A); h.Class("btn"u8); h.Class("mini"u8); h.Set(Attr.Href, BlockAddress(h.Texts, s)); h.T("prot.block"); h.Close(Tag.A);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Suggestions);
        page.Add(new El(Tag.P, new T("pr.sug.note")).Class("pr-note"));
        page.Add(new Table<SuggestionView>(_data.Items, [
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
}
