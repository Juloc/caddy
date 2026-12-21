using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Microsoft.AspNetCore.Http;
using Caddy.Services;
using Caddy.Shield;

namespace Caddy.Pages;

internal static class ShieldWords
{
    /// <summary>The words for a code a fetch failed with (<c>sh.err.*</c>), else the code itself.</summary>
    public static string Why(ref Html h, string? code) =>
        code is null ? "" : h.Texts.TryGet("sh.err." + code, out var words) ? System.Text.Encoding.UTF8.GetString(words) : code;

    /// <summary>"DB-IP" credit (CC BY 4.0): next to every country feature and in the page about the app.</summary>
    public static void Credit(ref Html h)
    {
        new LinkButton("https://db-ip.com", "sh.credit", ButtonKind.Quiet) { NewTab = true }.Write(ref h);
    }
}

/// <summary>The old address of the block lists leads to their section of the rules.</summary>
[Page("/protection/lists", "shield.read")]
public sealed class ShieldListsPage : Page
{
    public override ValueTask Load(PageContext c) { c.Redirect("/protection/rules#lists"); return ValueTask.CompletedTask; }
    public override void Define(PageBody page) { }
}

/// <summary>The switch of a block list: saved at once, in use with the next apply (<c>active=1</c> or <c>0</c>). No page of its own.</summary>
[Page("/protection/lists/{id}/active", "shield.write", PostOnly = true, MaxBody = 4096)]
public sealed class ShieldListActivePage(SaveShieldSettings save) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id");
        if (ShieldService.Sources.FirstOrDefault(x => x.Id == id) is not { } source) return PageResult.Fail(Error.NotFound());
        var result = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(source.Setting, form.Get("active") == "1")]));
        return result.Ok ? PageResult.Redirect("/protection/rules#lists", "sh.saved") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// "Abgewiesen" on the page of the numbers (Statistik): for each block list, and for each country that had a refusal, how many requests it turned away in the span the page has chosen (its own chooser decides, nothing is chosen here). Counted by the reader of the access log
/// from the proxy's marker (<c>X-Caddy-Refused</c>), per hour, kept 90 days. A list shows even with none; a country only when it refused something. One closed card with the total as its summary.
/// </summary>
internal sealed class RefusedCard(RefusedByData lists, RefusedByData countries) : IComponent
{
    public void Write(ref Html h)
    {
        long total = 0;
        foreach (var r in lists.Rows) total += r.Requests;
        foreach (var r in countries.Rows) total += r.Requests;
        var sub = System.Text.Encoding.UTF8.GetString(h.Texts.Get("stats.refused.sub")).Replace("{n}", StatsViewBody.Number(h.Texts, total), StringComparison.Ordinal);
        new FoldCard("stats.refused.title",
            new El(Tag.H3, new T("sh.lists.title")).Class("section-title"),
            new Muted("sh.refused.lists_note"),
            new RefusedTable(lists, Countries: false),
            new El(Tag.H3, new T("sh.country.title")).Class("section-title"),
            new Muted("sh.refused.countries_note"),
            new RefusedTable(countries, Countries: true)) { SubText = sub }.Write(ref h);
    }
}

/// <summary>The counts of one kind as a table: the list or the country, and how many requests it refused.</summary>
internal sealed record RefusedTable(RefusedByData Data, bool Countries) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = new List<RefusedCount>(Data.Rows.Count + ShieldService.Sources.Length);
        if (Countries) rows.AddRange(Data.Rows);
        else foreach (var s in ShieldService.Sources) rows.Add(new RefusedCount(s.Id, Data.Rows.FirstOrDefault(r => r.Key == s.Id)?.Requests ?? 0));
        new Table<RefusedCount>(rows, [
            new(Countries ? "sh.refused.col.country" : "sh.refused.col.list", Countries ? CountryCell : ListCell),
            new("sh.refused.col.requests", static (ref Html h, RefusedCount r) => h.Number((int)Math.Min(r.Requests, int.MaxValue))) { End = true },
        ], "sh.refused.none")
        {
            LabelKey = Countries ? "sh.country.title" : "sh.lists.title",
            Empty = new EmptyState(Ic.Shield, "sh.refused.none", "sh.refused.none_text"),
        }.Write(ref h);
    }

    private static void ListCell(ref Html h, RefusedCount r) { h.Open(Tag.Strong); h.T("sh.list." + r.Key); h.Close(Tag.Strong); }

    private static void CountryCell(ref Html h, RefusedCount r)
    {
        h.Open(Tag.Span); h.Class("cluster"u8);
        if (r.Key == RefusalCounter.Unknown) h.T("sh.refused.unknown");
        else { ProtectionWords.Country(ref h, r.Key); if (h.Texts.Has("country." + r.Key.ToLowerInvariant())) { h.Text(" "); h.T("country." + r.Key.ToLowerInvariant()); } }
        h.Close(Tag.Span);
    }
}

/// <summary>The two free lists of networks that known abuse comes from (Spamhaus DROP, FireHOL Level 1) as a table: the name with what is wrong or what the source asks to say, its state, when it was fetched, the way to the source and a switch. The app fetches them once a day.</summary>
internal sealed class ListsTable(IReadOnlyList<ShieldListView> lists, bool canWrite) : IComponent
{
    private static readonly Column<ShieldListView>[] Columns =
    [
        new("sh.refused.col.list", static (ref Html h, ShieldListView l) => Name(ref h, l)) { Wrap = true, KeepWide = true },
        new("dp.col.state", static (ref Html h, ShieldListView l) => State(ref h, l)) { State = true, Width = ColumnWidth.Medium },
        new("sh.col.fetched", static (ref Html h, ShieldListView l) => { if (l.FetchedAt is { } at) h.Ago(at); else h.Text("–"); }) { Width = ColumnWidth.Medium },
    ];

    private static void Name(ref Html h, ShieldListView l)
    {
        h.Open(Tag.Strong); h.T("sh.list." + l.Id); h.Close(Tag.Strong);
        if (l.Error is null && l.Note is not { Length: > 0 }) return;
        h.Open(Tag.Div);
        var why = l.Error is null ? null : ShieldWords.Why(ref h, l.Error);
        new Muted(new Piece((ref Html w) =>
        {
            if (why is null) { w.Text(l.Note!); return; }
            w.T("sh.failed", "why", why); if (l.State == "ok") { w.Text(" "); w.T("sh.kept_list"); }
        })) { Inline = true }.Write(ref h);
        h.Close(Tag.Div);
    }

    private static void State(ref Html h, ShieldListView l)
    {
        if (!l.Enabled) StateTag.Write(ref h, "hidden", "rt.state.off");
        else if (l.State == "never") StateTag.Write(ref h, "warn", "sh.state.never");
        else StateTag.Write(ref h, l.Live ? "ok" : "waiting", l.Live ? "sh.state.live" : "sh.state.waits");
    }

    public void Write(ref Html h) => new Table<ShieldListView>(lists, Columns, "sh.lists.title")
    {
        LabelKey = "sh.lists.title",
        Explorer = true,
        Key = "block-lists",
        Actions = static (ref Html w, ShieldListView l) => new Menu("table.row_menu", MenuItem.Link("sh.source", l.Home, Ic.External)).Write(ref w),
        Active = canWrite ? TableActive<ShieldListView>.ByKey("rt.active", static l => l.Enabled, static l => l.Id, "/protection/lists/", "/active", "/protection/rules#lists") : null,
    }.Write(ref h);
}

/// <summary>"Fetch now" (the button of the lists): the same fetch as the daily one, at most once an hour per source; new data is applied by the shield's own applier. It calls out to the sources, so it is the shield's Execute service. No page of its own (a get answers 405).</summary>
[Page("/protection/lists/refresh", "shield.write", PostOnly = true, MaxBody = 4096)]
public sealed class ShieldRefreshPage(RefreshShield refresh) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(refresh, default(None));
        return result.Ok ? PageResult.Redirect("/protection/rules#lists", "sh.refreshed") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// The countries as a tab of Protection: what the list does (off, block it, allow only it; a choice that can lock people out, so it has its Save), and every country with its flag and a switch that saves at once, the chosen ones first; a whole continent is a row
/// like a country. A search by name and two filters. It goes live with the next apply. The data is DB-IP's, fetched monthly; more networks than the proxy may be given are refused at the apply (the builder decides, nothing is decided here).
/// </summary>
[Page("/protection/countries", "shield.read", MaxBody = 4096)]
public sealed class ShieldCountriesPage(ReadShield read, SaveShieldSettings save) : Page
{
    private ShieldView _view = null!;
    private bool _canWrite, _chosenOnly;
    private string _q = "", _here = "/protection/countries";
    private string[] _in = [];
    private int _from;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("shield.write");
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _in = [.. c.QueryAll("in").Where(Continents.IsContinent)];
        _chosenOnly = c.QueryFlag("on") == true;
        _from = int.TryParse(c.Query("after"), out var n) && n > 0 ? n : 0;
        _here = c.Here;
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var mode = form.Get("mode");
        if (mode is not (Caddy.Shield.Shield.Off or Caddy.Shield.Shield.Block or Caddy.Shield.Shield.Allow)) return FormFail.Of(new Error(ErrorKind.Invalid, "invalid", "The country rule is not one of the choices."));
        var result = await c.Run(save, new SaveSettingsInput([mode == Caddy.Shield.Shield.Off ? SettingChange.Reset(ShieldService.CountryMode) : SettingChange.Text(ShieldService.CountryMode, mode)]));
        return result.Ok ? PageResult.Redirect("/protection/countries", "sh.saved") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Countries);
        if (_view.ApplyBlocked) page.Add(new Notice("warn", new T("sh.apply_blocked")));
        page.Add(new CountryRule(_view, Form, _canWrite));
        page.Add(new CountryTable(_view, _canWrite, _q, _in, _chosenOnly, _from, _here));
        page.Add(new Piece((ref Html h) => ShieldWords.Credit(ref h)));
    }
}

/// <summary>The switch of a country (<c>c-de</c>) or of a whole continent (<c>k-eu</c>): saved at once, in use with the next apply. No page of its own.</summary>
[Page("/protection/countries/{key}/active", "shield.write", PostOnly = true, MaxBody = 4096)]
public sealed class ShieldCountryActivePage(ReadShield read, SaveShieldSettings save) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;
    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var key = c.Route("key") ?? "";
        var code = key.Length == 4 ? key[2..].ToUpperInvariant() : "";
        var continent = key.StartsWith("k-", StringComparison.Ordinal);
        if (!(continent ? Continents.IsContinent(code) : key.StartsWith("c-", StringComparison.Ordinal) && Continents.IsCountry(code))) return PageResult.Fail(Error.NotFound());
        var now = await c.Run(read, default(None));
        if (!now.Ok) return PageResult.Fail(now.Error!);
        var codes = (continent ? now.Value.Country.Continents : now.Value.Country.Countries).Where(x => x != code).ToList();
        if (form.Get("active") == "1") codes.Add(code);
        codes.Sort(StringComparer.Ordinal);
        var setting = continent ? ShieldService.CountryContinents : ShieldService.CountryCodes;
        var result = await c.Run(save, new SaveSettingsInput([codes.Count == 0 ? SettingChange.Reset(setting) : new SettingChange(setting, System.Text.Json.JsonSerializer.Serialize(codes))]));
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/protection/countries", "sh.saved") : PageResult.Fail(result.Error!);
    }
}

/// <summary>What the list of countries does, in one card: the three choices with their Save, whether it runs, and the state of the data.</summary>
internal sealed class CountryRule(ShieldView view, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        var c = view.Country;
        var parts = new List<IComponent>();
        var tiles = new ChoiceTiles("mode", "sh.country.mode", state, [new Tile("off", "sh.mode.off"), new Tile("block", "sh.mode.block"), new Tile("allow", "sh.mode.allow")], c.Mode);
        if (canWrite) parts.Add(new Form("/protection/countries", tiles, new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("cluster end")) { Id = "countries-form" });
        else parts.Add(new T("sh.mode." + c.Mode));
        if (c.Mode == "allow") parts.Add(Notice.Warn("sh.allow.warn"));
        if (!c.DataReady) parts.Add(new Notice(c.Mode == "allow" ? "danger" : "warn", new Say(c.State == "error" ? "sh.data.failed" : "sh.data.none", ("why", ShieldWords.Why(ref h, c.Error)))));
        if (c.Mode != "off" && c.Ranges > c.MaxRanges) parts.Add(new Notice("danger", new Say("sh.too_large", ("max", ProtectionWords.Number(c.MaxRanges)))));
        var why = c.Error is null ? null : ShieldWords.Why(ref h, c.Error);
        var paths = view.AbroadPaths;
        parts.Add(new Muted(new Piece((ref Html w) =>
        {
            w.T("sh.never");
            if (c.DataReady) { w.Text(" "); w.T("sh.data.line", [("version", c.Version ?? ""), ("rows", ProtectionWords.Number(c.Rows))]); w.Text("."); }
            if (c.DataReady && why is not null) { w.Text(" "); w.T("sh.failed", "why", why); w.Text(" "); w.T("sh.kept_data"); }
            if (paths > 0 && c.Mode != "off") { w.Text(" "); w.Open(Tag.A); w.Set(Attr.Href, "/routes"); w.Plural("sh.abroad", paths); w.Close(Tag.A); }
        })));
        new Card(null, new El(Tag.Div, [.. parts]).Class("stack")).Write(ref h);
    }
}

/// <summary>A row of the countries: a country, or a whole continent; <paramref name="Via"/> is true for a country whose continent is chosen (it is on the list without its own switch).</summary>
internal sealed record CountryLine(string Key, string Code, bool Whole, string Continent, string Name, bool On, bool Via);

/// <summary>Every country with its flag and its switch, the chosen ones first, then the continents, then by name in the reader's language; twenty-five to a page. All from memory.</summary>
internal sealed class CountryTable(ShieldView view, bool canWrite, string q, string[] within, bool chosenOnly, int from, string here) : IComponent
{
    private const int PerPage = 25;

    private static readonly Column<CountryLine>[] Columns =
    [
        new("sh.refused.col.country", static (ref Html h, CountryLine l) => Name(ref h, l)) { Wrap = true, KeepWide = true },
        new("sh.col.continent", static (ref Html h, CountryLine l) => h.T(l.Whole ? "sh.whole" : "sh.cont." + l.Continent.ToLowerInvariant())) { Width = ColumnWidth.Medium },
    ];

    private static void Name(ref Html h, CountryLine l)
    {
        h.Open(Tag.Span); h.Class("line"u8);
        if (l.Whole) Icon.Write(ref h, Ic.Globe); else new Flag(l.Code) { Label = l.Name }.Write(ref h);
        h.Open(Tag.Span); h.Open(Tag.Strong); h.Text(l.Name); h.Close(Tag.Strong);
        if (l.Via) { h.Open(Tag.Div); new Muted("sh.via") { Inline = true }.Write(ref h); h.Close(Tag.Div); }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    /// <summary>A name for sorting and searching: small letters without their marks, so "Österreich" stands under O and "osterreich" finds it (the server runs without the rules of languages, so this is by hand).</summary>
    internal static string Fold(string name) => string.Create(name.Length, name, static (to, from) =>
    {
        const string Marked = "äàáâãåçèéêëìíîïñöòóôõøùúûüýÿšžđ", Plain = "aaaaaaceeeeiiiinoooooouuuuyyszd";
        for (var i = 0; i < to.Length; i++) { var ch = char.ToLowerInvariant(from[i]); var at = Marked.IndexOf(ch); to[i] = at < 0 ? ch : Plain[at]; }
    });

    public void Write(ref Html h)
    {
        var texts = h.Texts; var c = view.Country;
        string Say(string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
        var lines = new List<CountryLine>();
        foreach (var k in Continents.Codes) lines.Add(new CountryLine("k-" + k.ToLowerInvariant(), k, true, k, Say("sh.cont." + k.ToLowerInvariant()), c.Continents.Contains(k), false));
        foreach (var code in Continents.AllCountries)
        {
            var k = Continents.Of(code)!; var on = c.Countries.Contains(code);
            lines.Add(new CountryLine("c-" + code.ToLowerInvariant(), code, false, k, Say("country." + code.ToLowerInvariant()), on, !on && c.Continents.Contains(k)));
        }
        var asked = Fold(q);
        var shown = lines.Where(l => (q.Length == 0 || Fold(l.Name).Contains(asked, StringComparison.Ordinal) || l.Code.Equals(q, StringComparison.OrdinalIgnoreCase)) && (within.Length == 0 || within.Contains(l.Continent)) && (!chosenOnly || l.On || l.Via))
            .OrderBy(l => l.On ? 0 : l.Whole ? 1 : 2).ThenBy(l => Fold(l.Name), StringComparer.Ordinal).ToList();
        var parts = new List<string>();
        if (q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(q));
        foreach (var k in within) parts.Add("in=" + k);
        if (chosenOnly) parts.Add("on=1");
        parts.Add("after=" + (from + PerPage).ToString(System.Globalization.CultureInfo.InvariantCulture));
        new Table<CountryLine>(shown.Skip(from).Take(PerPage).ToList(), Columns, "sh.country.none")
        {
            LabelKey = "sh.country.title",
            Explorer = true,
            Key = "countries",
            Head = new FilterBar("sh.search", "/protection/countries",
                [FilterItem.Multi("in", "sh.col.continent", [.. Continents.Codes.Select(static k => new Choice(k, "sh.cont." + k.ToLowerInvariant()))], within), FilterItem.Toggle("on", "sh.only_chosen", chosenOnly)]) { SearchValue = q, SearchPlaceholderKey = "sh.search" },
            Foot = new Pager(from + PerPage < shown.Count ? "/protection/countries?" + string.Join('&', parts) : null),
            Active = canWrite ? TableActive<CountryLine>.ByKey("sh.col.chosen", static l => l.On, static l => l.Key, "/protection/countries/", "/active", here) : null,
        }.Write(ref h);
    }
}
