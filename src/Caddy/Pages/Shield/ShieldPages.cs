using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Caddy.Services;
using Caddy.Shield;

namespace Caddy.Pages;

/// <summary>Links the stylesheet of the two pages of the block lists and the countries.</summary>
internal sealed class ShieldStyle : IComponent
{
    public void Write(ref Html h) => h.Use("p/Shield.css");
}

internal static class ShieldWords
{
    /// <summary>The words for a code a fetch failed with (<c>sh.err.*</c>), else the code itself.</summary>
    public static string Why(ref Html h, string? code) =>
        code is null ? "" : h.Texts.TryGet("sh.err." + code, out var words) ? System.Text.Encoding.UTF8.GetString(words) : code;

    /// <summary>"DB-IP" credit (CC BY 4.0): next to every country feature and in the page about the app.</summary>
    public static void Credit(ref Html h)
    {
        h.Open(Tag.A); h.Class("sh-credit"u8); h.Set(Attr.Href, "https://db-ip.com"); h.NewTab(); h.T("sh.credit"); h.Close(Tag.A);
    }
}

/// <summary>
/// The two free lists of networks that known abuse comes from (Spamhaus DROP, FireHOL Level 1), as the second-to-last tab of Protection. A switch for each and a Save button (0.x saved on every change); "Fetch now" is its own small form. The app fetches the lists once a day and puts
/// changed data into use itself; switching one on or off goes live with the next apply. Everything that is fetched, parsed and kept is the shield's (nothing is decided here). Over the shield's store, which owns its connections and the country table in memory: Execute.
/// </summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the lists and the counts of what they refused are read over the shield's own store.
[Budget(Trips = 11)]
[Page("/protection/lists", "shield.read", MaxBody = 4096)]
public sealed class ShieldListsPage(ReadShield read, SaveShieldSettings save, ReadRefusedBy refusedBy) : Page
{
    private ShieldView _view = null!;
    private RefusedByData _refused = new("today", []);
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("shield.write");
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var counted = await c.Run(refusedBy, new RefusedByIn("list", c.Query(BackSpans.Param)));
        if (counted.Ok) _refused = counted.Value;     // the numbers are a nicety: without them the lists still stand
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var changes = ShieldService.Sources.Select(s => SettingChange.Flag(s.Setting, form.Get(s.Setting) == "1")).ToList();
        var result = await c.Run(save, new SaveSettingsInput(changes));
        return result.Ok ? PageResult.Redirect("/protection/lists", "sh.saved") : PageResult.Fail(result.Error!);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Lists);
        page.Add(new ShieldStyle());
        if (_view.ApplyBlocked) page.Add(new Notice("warn", new T("sh.apply_blocked")));
        page.Add(new ListsCard(_view.Lists, Form, _canWrite));
        page.Add(new RefusedCard(_refused, "/protection/lists", RefusedCard.Lists));
    }
}

/// <summary>
/// "What was refused": for each block list, or for each country that had a refusal, how many requests it turned away in the chosen span (the same chooser as the head of Protection: today, 7, 30 or 90 days). The numbers are counted by the
/// reader of the access log from the proxy's marker (<c>X-Caddy-Refused</c>), per hour, and kept 90 days. A list shows even with none; a country only when it refused something.
/// </summary>
internal sealed class RefusedCard(RefusedByData data, string path, bool countries) : IComponent
{
    public const bool Lists = false, Countries = true;

    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("panel"u8); h.Class("sh-card"u8);
        h.Open(Tag.H3); h.Class("section-title"u8); h.T("sh.refused.title"); h.Close(Tag.H3);
        h.Open(Tag.P); h.Class("pr-note"u8); h.T(countries ? "sh.refused.countries_note" : "sh.refused.lists_note"); h.Close(Tag.P);
        ProtectionHeadView.Spans(path, data.Span).Write(ref h);
        var rows = new List<RefusedCount>(data.Rows.Count + ShieldService.Sources.Length);
        if (countries) rows.AddRange(data.Rows);
        else foreach (var s in ShieldService.Sources) rows.Add(new RefusedCount(s.Id, data.Rows.FirstOrDefault(r => r.Key == s.Id)?.Requests ?? 0));
        new Table<RefusedCount>(rows, [
            new(countries ? "sh.refused.col.country" : "sh.refused.col.list", countries ? CountryCell : ListCell),
            new("sh.refused.col.requests", static (ref Html h, RefusedCount r) => { h.Open(Tag.Span); h.Class("pr-time"u8); h.Number((int)Math.Min(r.Requests, int.MaxValue)); h.Close(Tag.Span); }) { End = true },
        ], "sh.refused.none")
        {
            LabelKey = "sh.refused.title",
            Empty = new EmptyState(Ic.Shield, "sh.refused.none", "sh.refused.none_text"),
        }.Write(ref h);
        h.Close(Tag.Section);
    }

    private static void ListCell(ref Html h, RefusedCount r) { h.Open(Tag.Strong); h.T("sh.list." + r.Key); h.Close(Tag.Strong); }

    private static void CountryCell(ref Html h, RefusedCount r)
    {
        h.Open(Tag.Span); h.Class("pr-addr-cell"u8);
        if (r.Key == RefusalCounter.Unknown) h.T("sh.refused.unknown");
        else { ProtectionWords.Country(ref h, r.Key); if (h.Texts.Has("country." + r.Key.ToLowerInvariant())) { h.Text(" "); h.T("country." + r.Key.ToLowerInvariant()); } }
        h.Close(Tag.Span);
    }
}

internal sealed class ListsCard(IReadOnlyList<ShieldListView> lists, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("panel"u8); h.Class("sh-card"u8);
        h.Open(Tag.Div); h.Class("sh-head"u8);
        h.Open(Tag.H3); h.Class("section-title"u8); h.T("sh.lists.title"); h.Close(Tag.H3);
        if (canWrite) new PostButton("/protection/lists/refresh", "sh.refresh") { Kind = ButtonKind.Tonal, Mini = false, IconName = Ic.Refresh }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("pr-note"u8); h.T("sh.lists.note"); h.Close(Tag.P);
        var rows = new IComponent[lists.Count + 1];
        for (var i = 0; i < lists.Count; i++) rows[i] = new ListRow(lists[i], state, canWrite);
        rows[^1] = canWrite ? new El(Tag.Div, new Button("common.save")).Class("form-actions") : new El(Tag.Div);
        new Form("/protection/lists", rows).Write(ref h);
        h.Open(Tag.P); h.Class("sh-small"u8); h.T("sh.lists.when"); h.Close(Tag.P);
        h.Close(Tag.Section);
    }
}

/// <summary>One list: its switch (a box of the form), its state as a chip, what is known of it (how many networks, when it was fetched), why the last fetch failed, and the way to the source.</summary>
internal sealed class ListRow(ShieldListView l, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("sh-row"u8);
        h.Open(Tag.Div); h.Class("sh-row-main"u8);
        if (canWrite) new FormSwitch(l.Id == "drop" ? ShieldService.DropKey : ShieldService.FireholKey, "sh.list." + l.Id, state, l.Enabled).Write(ref h);
        else { h.Open(Tag.Strong); h.T("sh.list." + l.Id); h.Close(Tag.Strong); }
        if (l.State != "never" || l.FetchedAt is not null)
        {
            h.Open(Tag.Span); h.Class("sh-facts"u8);
            if (l.State != "never") h.T("sh.count", ("n", l.Count));
            if (l.State != "never" && l.FetchedAt is not null) h.Text(" · ");
            if (l.FetchedAt is { } at) { h.T("sh.fetched_pre"); h.Text(" "); h.Ago(at); }
            h.Close(Tag.Span);
        }
        if (l.Note is { Length: > 0 } note) { h.Open(Tag.Span); h.Class("sh-note"u8); h.Text(note); h.Close(Tag.Span); }
        if (l.Error is not null)
        {
            h.Open(Tag.Span); h.Class("sh-err"u8); Icon.Write(ref h, Ic.Alert);
            h.Open(Tag.Span); h.T("sh.failed", "why", ShieldWords.Why(ref h, l.Error)); if (l.State == "ok") { h.Text(" "); h.T("sh.kept_list"); } h.Close(Tag.Span);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("sh-row-end"u8);
        h.Open(Tag.Span); h.Class("badge"u8);
        if (!l.Enabled) h.T("sh.state.off");
        else if (l.State == "never") { h.Class("warn"u8); h.T("sh.state.never"); }
        else if (l.Live) { h.Class("ok"u8); h.T("sh.state.live"); }
        else { h.Class("warn"u8); h.T("sh.state.waits"); }
        h.Close(Tag.Span);
        h.Open(Tag.A); h.Class("btn"u8); h.Class("mini"u8); h.Class("quiet"u8); h.Set(Attr.Href, l.Home); h.NewTab();
        Icon.Write(ref h, "external"); h.T("sh.source"); h.Close(Tag.A);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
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
        return result.Ok ? PageResult.Redirect("/protection/lists", "sh.refreshed") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// The country rule as the last-but-one tab: what the list does (off, block it, allow only it), whole continents, the chosen countries (boxes to untick) and one to add, all in one form with a Save button (0.x saved on every change). It goes live with the next apply. The data of the countries
/// is DB-IP's, fetched monthly and kept in the data folder; the page says how many networks the selection is, and that more than the proxy may be given is refused at the apply (the builder decides, nothing is decided here).
/// </summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the lists and the counts of what they refused are read over the shield's own store.
[Budget(Trips = 11)]
[Page("/protection/countries", "shield.read", MaxBody = 16 * 1024)]
public sealed class ShieldCountriesPage(ReadShield read, SaveShieldSettings save, ReadRefusedBy refusedBy) : Page
{
    private ShieldView _view = null!;
    private RefusedByData _refused = new("today", []);
    private bool _canWrite;

    /// <summary>What the form offers to tick: every continent and every country of the table (the post is read against these).</summary>
    internal static readonly CheckRow[] ContinentRows = [.. Continents.Codes.Select(k => new CheckRow(k, "sh.cont." + k.ToLowerInvariant()))];
    internal static readonly CheckRow[] CountryRows = [.. Continents.AllCountries.Order(StringComparer.Ordinal).Select(code => new CheckRow(code, "country." + code.ToLowerInvariant()))];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("shield.write");
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var counted = await c.Run(refusedBy, new RefusedByIn("country", c.Query(BackSpans.Param)));
        if (counted.Ok) _refused = counted.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var mode = form.Get("mode");
        if (mode is not (Caddy.Shield.Shield.Off or Caddy.Shield.Shield.Block or Caddy.Shield.Shield.Allow)) return FormFail.Of(new Error(ErrorKind.Invalid, "invalid", "The country rule is not one of the choices."));
        // the ticked boxes are checked against what the form offered (every continent, every country of the table): a value that is none is a forged form and stands at its field
        var wrong = new Dictionary<string, string>();
        if (!CheckList.TryRead(form, "continents", ContinentRows, out var ticked)) wrong["continents"] = Validator.NotValid;
        if (!CheckList.TryRead(form, "countries", CountryRows, out var kept)) wrong["countries"] = Validator.NotValid;
        if (wrong.Count > 0) return PageResult.ShowAgain(new Error(ErrorKind.Invalid, "invalid", "Please check the marked fields.", wrong));
        var countries = kept.ToList();
        if (form.Get("add") is { Length: 2 } add && Continents.IsCountry(add) && !countries.Contains(add)) countries.Add(add);
        var continents = ticked.ToList();
        countries.Sort(StringComparer.Ordinal); continents.Sort(StringComparer.Ordinal);
        var changes = new List<SettingChange>
        {
            mode == Caddy.Shield.Shield.Off ? SettingChange.Reset(ShieldService.CountryMode) : SettingChange.Text(ShieldService.CountryMode, mode),
            countries.Count == 0 ? SettingChange.Reset(ShieldService.CountryCodes) : new SettingChange(ShieldService.CountryCodes, System.Text.Json.JsonSerializer.Serialize(countries)),
            continents.Count == 0 ? SettingChange.Reset(ShieldService.CountryContinents) : new SettingChange(ShieldService.CountryContinents, System.Text.Json.JsonSerializer.Serialize(continents)),
        };
        var result = await c.Run(save, new SaveSettingsInput(changes));
        return result.Ok ? PageResult.Redirect("/protection/countries", "sh.saved") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Countries);
        page.Add(new ShieldStyle());
        if (_view.ApplyBlocked) page.Add(new Notice("warn", new T("sh.apply_blocked")));
        page.Add(new CountriesCard(_view, Form, _canWrite));
        page.Add(new RefusedCard(_refused, "/protection/countries", RefusedCard.Countries));
    }
}

internal sealed class CountriesCard(ShieldView view, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        var c = view.Country;
        h.Open(Tag.Section); h.Class("panel"u8); h.Class("sh-card"u8);
        h.Open(Tag.H3); h.Class("section-title"u8); h.T("sh.country.title"); h.Close(Tag.H3);
        h.Open(Tag.P); h.Class("pr-note"u8); h.T("sh.country.note"); h.Close(Tag.P);
        if (canWrite) { Choices(ref h, c); Facts(ref h, c); }
        else { Facts(ref h, c); }
        h.Open(Tag.P); h.Class("sh-small"u8); h.T("sh.never"); h.Close(Tag.P);
        ShieldWords.Credit(ref h);
        h.Close(Tag.Section);
    }

    private void Choices(ref Html h, ShieldCountryView c)
    {
        var inForm = new List<IComponent>
        {
            new ChoiceTiles("mode", "sh.country.mode", state, [new Tile("off", "sh.mode.off"), new Tile("block", "sh.mode.block"), new Tile("allow", "sh.mode.allow")], c.Mode),
        };
        if (c.Mode == "allow") inForm.Add(new El(Tag.P, new T("sh.allow.warn")).Class("sh-small"));
        inForm.Add(new El(Tag.Div, new CheckList("continents", "sh.country.continents", state, [.. view.Continents.Select(k => new CheckRow(k, "sh.cont." + k.ToLowerInvariant(), c.Continents.Contains(k)))])).Class("sh-checks"));
        if (c.Countries.Count > 0 || state.Error("countries") is not null) inForm.Add(new El(Tag.Div, new CheckList("countries", "sh.country.chosen", state, [.. c.Countries.Select(code => new CheckRow(code, "country." + code.ToLowerInvariant(), true))])).Class("sh-checks"));
        else inForm.Add(new El(Tag.P, new T("sh.country.none")).Class("sh-small"));
        var free = view.Catalog.Where(x => !c.Countries.Contains(x.Code)).Select(x => new Choice(x.Code, "country." + x.Code.ToLowerInvariant())).ToList();
        free.Insert(0, new Choice("", "sh.country.add_choose"));
        inForm.Add(new FormSelect("add", "sh.country.add", state, [.. free]) { Search = true });
        inForm.Add(new El(Tag.Div, new Button("common.save")).Class("form-actions"));
        new Form("/protection/countries", [.. inForm]) { Id = "countries" }.Write(ref h);
    }

    private void Facts(ref Html h, ShieldCountryView c)
    {
        if (!c.DataReady)
        {
            new Notice(c.Mode == "allow" ? "danger" : "warn", new Say(c.State == "error" ? "sh.data.failed" : "sh.data.none", ("why", ShieldWords.Why(ref h, c.Error)))).Write(ref h);
        }
        else
        {
            h.Open(Tag.P); h.Class("sh-facts"u8);
            h.T("sh.data.line", [("version", c.Version ?? ""), ("rows", ProtectionWords.Number(c.Rows))]);
            if (c.FetchedAt is { } at) { h.Text(" · "); h.T("sh.fetched_pre"); h.Text(" "); h.Ago(at); }
            h.Close(Tag.P);
            if (c.Error is not null) { h.Open(Tag.P); h.Class("sh-err"u8); Icon.Write(ref h, Ic.Alert); h.Open(Tag.Span); h.T("sh.failed", "why", ShieldWords.Why(ref h, c.Error)); h.Text(" "); h.T("sh.kept_data"); h.Close(Tag.Span); h.Close(Tag.P); }
        }
        if (c.Mode != "off" && (c.Countries.Count > 0 || c.Continents.Count > 0))
        {
            var over = c.Ranges > c.MaxRanges;
            h.Open(Tag.P); h.Class("sh-range"u8); if (over) h.Class("over"u8); h.T(c.Ranges == 1 ? "sh.ranges.one" : "sh.ranges.other", [("n", ProtectionWords.Number(c.Ranges)), ("max", ProtectionWords.Number(c.MaxRanges))]); h.Close(Tag.P);
            if (over) new Notice("danger", new Say("sh.too_large", ("max", ProtectionWords.Number(c.MaxRanges)))).Write(ref h);
            h.Open(Tag.Span); h.Class("badge"u8); h.Class(c.Live ? "ok" : "warn"); h.T(c.Live ? "sh.state.live" : "sh.state.waits"); h.Close(Tag.Span);
        }
    }
}
