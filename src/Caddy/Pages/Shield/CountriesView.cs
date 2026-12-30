using System.Globalization;
using Base.Ui;
using Caddy.Services;
using Caddy.Shield;

namespace Caddy.Pages;

/// <summary>
/// The country rule: the three choices with a sentence and the Save button, what the data says and every warning, then the table of the continents and countries with a switch each. It is one form, so what is stored is what is switched on when the button is pressed. The search, the continent and "only chosen" above the table
/// only hide rows (a small module, <c>Countries.js</c>): their fields belong to no form, so nothing about them is sent and Enter in the search saves nothing.
/// </summary>
internal sealed class CountriesView(ShieldView view, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        var c = view.Country;
        var rows = Rows(ref h);
        var card = new List<IComponent>();
        if (canWrite)
        {
            card.Add(new ChoiceTiles("mode", "sh.country.mode", state, [new Tile("off", "sh.mode.off", "sh.mode.off_line"), new Tile("block", "sh.mode.block", "sh.mode.block_line"), new Tile("allow", "sh.mode.allow", "sh.mode.allow_line")], c.Mode));
            if (c.Mode == "allow") card.Add(new Muted("sh.allow.warn"));
        }
        // what the data says stands compactly beside the Save button, so the table starts high on the page
        card.Add(new FootFacts(new CountryFacts(view), canWrite ? new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check } : null));
        var table = new Table<CountryRow>(rows, [
            new("pr.col.country", static (ref Html h, CountryRow r) => Name(ref h, r)),
            new("pr.col.continent", static (ref Html h, CountryRow r) => { if (r.Continent is { } k) h.T("sh.cont." + k.ToLowerInvariant()); else h.T("sh.whole_continent"); }) { Width = ColumnWidth.Medium },
        ], "sh.country.none")
        {
            LabelKey = "sh.country.title",
            Explorer = true,
            Key = "pr-countries",
            OneLineRows = true,
            SideBySide = true,
            BarOnPhone = true,
            Head = new CountryFilter(view.Continents),
            // the switch stands where a row's actions stand: the table writes that cell once (a column's cell is written again for the second line on a phone, and a box twice in the form would keep a country chosen that was switched off)
            Actions = (ref Html h, CountryRow r) => Switch(ref h, r, canWrite),
            ShowActionsOnPhone = true,
        };
        var choose = new Card(null, new El(Tag.Div, [.. card]).Class("stack"));
        var errors = new Markup((ref Html w) => { Error(ref w, "continents"); Error(ref w, "countries"); });
        h.Use("p/Countries.js");
        if (canWrite) new Form("/protection/countries", choose, errors, table) { Id = "countries-form" }.Write(ref h);
        else { choose.Write(ref h); table.Write(ref h); }
    }

    private void Error(ref Html h, string name)
    {
        if (state.Error(name) is null) return;
        h.Open(Tag.P); h.Class("field-error"u8); h.Set(Attr.Id, "f-" + name + "-error"); Icon.WriteSmall(ref h, Ic.Alert);
        h.Open(Tag.Span); h.T("form.error.invalid"); h.Close(Tag.Span);
        h.Close(Tag.P);
    }

    /// <summary>The chosen ones first (continents, then countries by their names), then the rest; after a failed post the switches show what was sent.</summary>
    private List<CountryRow> Rows(ref Html h)
    {
        var c = view.Country;
        var owns = state.WasPosted("countries-form");
        var sentContinents = owns ? state.Values("continents", []) : null;
        var sentCountries = owns ? state.Values("countries", []) : null;
        bool On(IReadOnlyList<string>? sent, IReadOnlyList<string> stored, string code) => (sent ?? stored).Contains(code);
        var texts = h.Texts;
        string Word(string key) => System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(texts.Get(key)));
        var rows = new List<CountryRow>(view.Catalog.Count + view.Continents.Count);
        foreach (var k in view.Continents) rows.Add(new CountryRow(k, Word("sh.cont." + k.ToLowerInvariant()), null, On(sentContinents, c.Continents, k)));
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in view.Catalog) names[e.Code] = e.Continent;
        foreach (var code in c.Countries) names.TryAdd(code, "");        // a chosen code the catalogue does not have is still shown, to be switched off
        foreach (var (code, continent) in names) rows.Add(new CountryRow(code, Word("country." + code.ToLowerInvariant()), continent.Length == 0 ? null : continent, On(sentCountries, c.Countries, code), Country: true));
        return [.. rows.OrderByDescending(r => r.On).ThenBy(r => r.Country).ThenBy(r => r.Name, StringComparer.InvariantCultureIgnoreCase)];
    }

    private static void Name(ref Html h, CountryRow r)
    {
        new MarkedText(new Markup((ref Html w) =>
        {
            new MarkSlot(r.Country ? new Flag(r.Code) { Width = 20, Label = r.Name } : new Markup((ref Html f) => Icon.Write(ref f, Ic.Globe))).Write(ref w);
            new CutText(new Markup((ref Html c) => { c.Open(Tag.Strong); c.Text(r.Name); c.Close(Tag.Strong); })).Write(ref w);
        })) { Data = [("data-cont", r.Country ? r.Continent ?? "" : r.Code), ("data-name", (r.Name + " " + r.Code).ToLowerInvariant())] }.Write(ref h);
    }

    private static void Switch(ref Html h, CountryRow r, bool canWrite)
    {
        h.Open(Tag.Label); h.Class("switch"u8); h.Class("reverse"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.Role, "switch"); h.Set(Attr.NameOf, r.Country ? "countries" : "continents"); h.Set(Attr.Value, r.Code); if (r.On) h.Flag(Attr.Checked);
        h.Set(Attr.AriaLabel, r.Name); if (!canWrite) h.Flag(Attr.Disabled);
        h.Open(Tag.Span); h.Class("sw"u8); h.Close(Tag.Span);
        h.Close(Tag.Label);
    }
}

/// <summary>A row of the table of countries: a continent (no <c>Continent</c>, not a country) or a country.</summary>
internal sealed record CountryRow(string Code, string Name, string? Continent, bool On, bool Country = false);

/// <summary>The search, the continent and "only chosen" above the table. Hidden until the module shows them (without script every row is there). No field belongs to a form (<c>form</c> names none).</summary>
internal sealed class CountryFilter(IReadOnlyList<string> continents) : IComponent
{
    private static readonly Attr FormAttr = Attr.FormId;

    public void Write(ref Html h)
    {
        var search = new Markup((ref Html w) => { w.Open(Tag.Input); w.Set(Attr.Type, "search"); w.Class("input"u8); w.Set(FormAttr, "none"); w.Set(Attr.Of("data-q"), "1"); w.AttrT(Attr.Placeholder, "sh.country.search"); w.AttrT(Attr.AriaLabel, "sh.country.search"); w.Set(Attr.Autocomplete, "off"); });
        var continent = new Markup((ref Html w) =>
        {
            w.Open(Tag.Select); w.Class("input"u8); w.Set(FormAttr, "none"); w.Set(Attr.Of("data-c"), "1"); w.AttrT(Attr.AriaLabel, "pr.col.continent");
            w.Open(Tag.Option); w.Set(Attr.Value, ""); w.T("sh.continent_any"); w.Close(Tag.Option);
            foreach (var k in continents) { w.Open(Tag.Option); w.Set(Attr.Value, k); w.T("sh.cont." + k.ToLowerInvariant()); w.Close(Tag.Option); }
            w.Close(Tag.Select);
        });
        var only = new Markup((ref Html w) =>
        {
            w.Open(Tag.Label); w.Class("switch"u8);
            w.Open(Tag.Input); w.Set(Attr.Type, "checkbox"); w.Set(Attr.Role, "switch"); w.Set(FormAttr, "none"); w.Set(Attr.Of("data-only"), "1");
            w.Open(Tag.Span); w.Class("sw"u8); w.Close(Tag.Span);
            w.Open(Tag.Span); w.Class("switch-text"u8); w.T("sh.only_chosen"); w.Close(Tag.Span);
            w.Close(Tag.Label);
        });
        // "pr-none" is the script's hook only: the line that says nothing was found
        var none = new Markup((ref Html w) => { w.Open(Tag.P); w.Class("muted"u8); w.Class("pr-none"u8); w.Flag(Attr.Hidden); w.T("sh.none_found"); w.Close(Tag.P); });
        new NarrowRow(search, continent, only, none) { Data = [("data-countries", "1")] }.Write(ref h);
    }
}

/// <summary>What the data says and every warning of the country rule, the same words and the same conditions as before the move.</summary>
internal sealed class CountryFacts(ShieldView view) : IComponent
{
    public void Write(ref Html h)
    {
        var c = view.Country;
        if (!c.DataReady)
        {
            new Notice(c.Mode == "allow" ? "danger" : "warn", new Say(c.State == "error" ? "sh.data.failed" : "sh.data.none", ("why", ShieldWords.Why(ref h, c.Error)))).Write(ref h);
        }
        else
        {
            new Muted(new Markup((ref Html w) =>
            {
                w.T("sh.data.line", [("version", c.Version ?? ""), ("rows", ProtectionWords.Number(c.Rows))]);
                if (c.FetchedAt is { } at) { w.Text(" · "); w.T("sh.fetched_pre"); w.Text(" "); w.Ago(at); }
            })).Write(ref h);
            if (c.Error is not null) { var why = ShieldWords.Why(ref h, c.Error); new QuietLine(Ic.Alert, new Markup((ref Html w) => { w.T("sh.failed", "why", why); w.Text(" "); w.T("sh.kept_data"); })).Write(ref h); }
        }
        if (c.Mode != "off" && (c.Countries.Count > 0 || c.Continents.Count > 0))
        {
            var over = c.Ranges > c.MaxRanges;
            // how much the choice is matters to a person only near the limit
            if (c.Ranges > c.MaxRanges / 5 * 4) new Muted(new Markup((ref Html w) => w.T(c.Ranges == 1 ? "sh.ranges.one" : "sh.ranges.other", [("n", ProtectionWords.Number(c.Ranges)), ("max", ProtectionWords.Number(c.MaxRanges))]))).Write(ref h);
            if (over) new Notice("danger", new Say("sh.too_large", ("max", ProtectionWords.Number(c.MaxRanges)))).Write(ref h);
            h.Open(Tag.Div); h.Class("cluster"u8);
            Badge.Write(ref h, c.Live ? "sh.state.live" : "sh.state.waits", c.Live ? "ok" : "warn");
            h.Close(Tag.Div);
        }
        new Muted("sh.never").Write(ref h);
        h.Open(Tag.Div); h.Class("cluster"u8);
        if (view.AbroadPaths > 0 && c.Mode != "off")
        {
            var paths = view.AbroadPaths;
            new LinkButton("/routes", paths == 1 ? "sh.abroad.one" : "sh.abroad.other", ButtonKind.Quiet) { Words = [("n", paths.ToString(CultureInfo.InvariantCulture))] }.Write(ref h);
        }
        ShieldWords.Credit(ref h);
        h.Close(Tag.Div);
    }
}
