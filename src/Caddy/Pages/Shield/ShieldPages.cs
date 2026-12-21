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

/// <summary>
/// The two free lists of networks that known abuse comes from (Spamhaus DROP, FireHOL Level 1), as the second-to-last tab of Protection. A switch for each and a Save button (0.x saved on every change); "Fetch now" is its own small form. The app fetches the lists once a day and puts
/// changed data into use itself; switching one on or off goes live with the next apply. Everything that is fetched, parsed and kept is the shield's (nothing is decided here). The status is one batch over the request's connection (<c>ShieldService.AddReads</c>).
/// </summary>
[Page("/protection/lists", "shield.read", MaxBody = 4096)]
public sealed class ShieldListsPage(ReadShield read, SaveShieldSettings save) : Page
{
    private ShieldView _view = null!;
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        if (HttpMethods.IsGet(c.Request.Method)) { c.Redirect("/protection/rules#lists"); return; }      // a section of "Regeln" now (user test C5); only a post that failed shows this page again
        _canWrite = c.Allows("shield.write");
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var changes = ShieldService.Sources.Select(s => SettingChange.Flag(s.Setting, form.Get(s.Setting) == "1")).ToList();
        var result = await c.Run(save, new SaveSettingsInput(changes));
        return result.Ok ? PageResult.Redirect("/protection/rules#lists", "sh.saved") : PageResult.Fail(result.Error!);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Rules);
        if (_view.ApplyBlocked) page.Add(new Notice("warn", new T("sh.apply_blocked")));
        page.Add(new ListsCard(_view.Lists, Form, _canWrite));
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

internal sealed class ListsCard(IReadOnlyList<ShieldListView> lists, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        // "waits for the apply" once, in the head, not on each row
        var waits = lists.Any(l => l.Enabled && l.State != "never" && !l.Live);
        var rows = new List<IComponent> { new RowList(lists.Select(l => (IComponent)new ShieldRow(l, state, canWrite))) };
        if (canWrite) rows.Add(new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("cluster end"));
        new Card("sh.lists.title", new Muted("sh.lists.note"), new Form("/protection/lists", [.. rows]), new Muted("sh.lists.when"))
        {
            Action = new Markup((ref Html w) =>
            {
                if (waits) Badge.Write(ref w, "sh.state.waits", "warn");
                if (canWrite) new PostButton("/protection/lists/refresh", "sh.refresh") { Kind = ButtonKind.Tonal, Mini = false, IconName = Ic.Refresh }.Write(ref w);
            }),
        }.Write(ref h);
    }
}

/// <summary>One list as one compact row: its switch (a box of the form) with its name, when it was fetched (or that it was not), why the last fetch failed, and the way to the source.</summary>
internal sealed class ShieldRow(ShieldListView l, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        var title = canWrite
            ? new FormSwitch(l.Id == "drop" ? ShieldService.DropKey : ShieldService.FireholKey, "sh.list." + l.Id, state, l.Enabled)
            : (IComponent)new El(Tag.Strong, new T("sh.list." + l.Id));
        var extra = new List<IComponent>();
        if (l.Note is { Length: > 0 } note) extra.Add(new Muted(new Text(note)));
        if (l.Error is not null)
        {
            var error = l.Error; var kept = l.State == "ok";
            extra.Add(new QuietLine(Ic.Alert, new Markup((ref Html w) => { w.T("sh.failed", "why", ShieldWords.Why(ref w, error)); if (kept) { w.Text(" "); w.T("sh.kept_list"); } })));
        }
        var end = new List<IComponent>();
        if (l.Enabled && l.State == "never") end.Add(new Markup(static (ref Html w) => Badge.Write(ref w, "sh.state.never", "warn")));
        else if (l.FetchedAt is { } at) end.Add(new Muted(new Markup((ref Html w) => w.Ago(at))));
        end.Add(new LinkButton(l.Home, "sh.source", ButtonKind.Quiet) { IconName = "external", IconOnly = true, Mini = true, NewTab = true });
        // name with its switch first, the time and the link after it on the same line; on a phone, when they do not fit, they wrap below
        var line = new El(Tag.Div, new El(Tag.Div, title).Class("grow"), new El(Tag.Div, [.. end]).Class("cluster")).Class("cluster");
        new El(Tag.Li, [line, .. extra]).Write(ref h);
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
        return result.Ok ? PageResult.Redirect("/protection/rules#lists", "sh.refreshed") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// The country rule as the last-but-one tab: what the list does (off, block it, allow only it), whole continents, the chosen countries (boxes to untick) and one to add, all in one form with a Save button (0.x saved on every change). It goes live with the next apply. The data of the countries
/// is DB-IP's, fetched monthly and kept in the data folder; the page says how many networks the selection is, and that more than the proxy may be given is refused at the apply (the builder decides, nothing is decided here).
/// </summary>
[Page("/protection/countries", "shield.read", MaxBody = 16 * 1024)]
public sealed class ShieldCountriesPage(ReadShield read, SaveShieldSettings save) : Page
{
    private ShieldView _view = null!;
    private bool _canWrite;

    /// <summary>What the form offers to tick: every continent and every country of the table (the post is read against these).</summary>
    internal static readonly CheckRow[] ContinentRows = [.. Continents.Codes.Select(k => new CheckRow(k, "sh.cont." + k.ToLowerInvariant()))];
    internal static readonly CheckRow[] CountryRows = [.. Continents.AllCountries.Order(StringComparer.Ordinal).Select(code => new CheckRow(code, "country." + code.ToLowerInvariant()))];

    public override async ValueTask Load(PageContext c)
    {
        if (HttpMethods.IsGet(c.Request.Method)) { c.Redirect("/protection/rules#countries"); return; }
        _canWrite = c.Allows("shield.write");
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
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
        return result.Ok ? PageResult.Redirect("/protection/rules#countries", "sh.saved") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Rules);
        if (_view.ApplyBlocked) page.Add(new Notice("warn", new T("sh.apply_blocked")));
        page.Add(new CountriesCard(_view, Form, _canWrite));
    }
}

/// <summary>The countries as a closed card: its summary says what the list does and for whom ("Liste sperren: China, Russland"); the form, the data and the state are inside.</summary>
internal sealed class CountriesCard(ShieldView view, FormState state, bool canWrite) : IComponent
{
    private const int Named = 3;

    public void Write(ref Html h)
    {
        var c = view.Country;
        new FoldCard("sh.country.title", new CountriesBody(view, state, canWrite)) { SubText = Summary(ref h, c), Open = state.Error("countries") is not null || state.Error("continents") is not null }.Write(ref h);
    }

    private static string Summary(ref Html h, ShieldCountryView c)
    {
        var texts = h.Texts;
        string Name(string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
        if (c.Mode == "off") return Name("sh.mode.off");
        var names = c.Continents.Select(k => Name("sh.cont." + k.ToLowerInvariant())).Concat(c.Countries.Select(code => Name("country." + code.ToLowerInvariant()))).ToList();
        var mode = Name("sh.mode." + c.Mode);
        if (names.Count == 0) return mode;
        return mode + ": " + string.Join(", ", names.Take(Named)) + (names.Count > Named ? " +" + (names.Count - Named).ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
    }
}

internal sealed class CountriesBody(ShieldView view, FormState state, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        var c = view.Country;
        new Muted("sh.country.note").Write(ref h);
        if (canWrite) { Choices(ref h, c); Facts(ref h, c); }
        else { Facts(ref h, c); }
        new Muted("sh.never").Write(ref h);
        if (view.AbroadPaths > 0 && c.Mode != "off")
        {
            var paths = view.AbroadPaths;
            new Muted(new Markup((ref Html w) => { w.Open(Tag.A); w.Set(Attr.Href, "/routes"); w.Plural("sh.abroad", paths); w.Close(Tag.A); })).Write(ref h);
        }
        ShieldWords.Credit(ref h);
    }

    private void Choices(ref Html h, ShieldCountryView c)
    {
        var inForm = new List<IComponent>
        {
            new ChoiceTiles("mode", "sh.country.mode", state, [new Tile("off", "sh.mode.off"), new Tile("block", "sh.mode.block"), new Tile("allow", "sh.mode.allow")], c.Mode),
        };
        if (c.Mode == "allow") inForm.Add(new Muted("sh.allow.warn"));
        inForm.Add(new CheckList("continents", "sh.country.continents", state, [.. view.Continents.Select(k => new CheckRow(k, "sh.cont." + k.ToLowerInvariant(), c.Continents.Contains(k)))]));
        if (c.Countries.Count > 0 || state.Error("countries") is not null) inForm.Add(new CheckList("countries", "sh.country.chosen", state, [.. c.Countries.Select(code => new CheckRow(code, "country." + code.ToLowerInvariant(), true))]));
        else inForm.Add(new Muted("sh.country.none"));
        var free = view.Catalog.Where(x => !c.Countries.Contains(x.Code)).Select(x => new Choice(x.Code, "country." + x.Code.ToLowerInvariant())).ToList();
        free.Insert(0, new Choice("", "sh.country.add_choose"));
        inForm.Add(new FormSelect("add", "sh.country.add", state, [.. free]) { Search = true });
        inForm.Add(new Button("common.save") { IconName = Ic.Check });
        new Form("/protection/countries", [.. inForm]) { Id = "countries-form" }.Write(ref h);
    }

    private void Facts(ref Html h, ShieldCountryView c)
    {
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
            new Muted(new Markup((ref Html w) => w.T(c.Ranges == 1 ? "sh.ranges.one" : "sh.ranges.other", [("n", ProtectionWords.Number(c.Ranges)), ("max", ProtectionWords.Number(c.MaxRanges))]))).Write(ref h);
            if (over) new Notice("danger", new Say("sh.too_large", ("max", ProtectionWords.Number(c.MaxRanges)))).Write(ref h);
            Badge.Write(ref h, c.Live ? "sh.state.live" : "sh.state.waits", c.Live ? "ok" : "warn");
        }
    }
}
