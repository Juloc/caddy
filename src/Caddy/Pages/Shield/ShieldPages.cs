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
        ProtectionFrame.Add(page, ProtectionFrame.Rules, ProtectionTop.None);
        if (_view.ApplyBlocked) page.Add(new Notice("warn", new T("sh.apply_blocked")));
        page.Add(new ListsCard(_view.Lists, Form, _canWrite));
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
/// The country rule, a tab of its own: what the list does (off, block it, allow only it) as three cards with a Save button, and under it the continents and every country as one table with a switch each, all in one form (0.x saved on every change; here nothing is saved without the button). It goes live with the next
/// apply. The data of the countries is DB-IP's, fetched monthly and kept in the data folder; the page says how many networks the selection is, and that more than the proxy may be given is refused at the apply (the builder decides, nothing is decided here).
/// </summary>
[Page("/protection/countries", "shield.read", MaxBody = 16 * 1024)]
[Budget(Calls = 6, Trips = 16, Kb = 200)]       // every country is a row of the table (about 250), and what runs in the proxy opens connections of its own
public sealed class ShieldCountriesPage(ReadShield read, SaveShieldSettings save, ReadProtectionHead numbers, ReadProtectionChart chart) : Page
{
    private ShieldView _view = null!;
    private ProtectionTop _top = ProtectionTop.None;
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
        _top = await ProtectionTop.Load(c, numbers, chart);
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
        ProtectionFrame.Add(page, ProtectionFrame.Countries, _top);
        if (_view.ApplyBlocked) page.Add(new Notice("warn", new T("sh.apply_blocked")));
        page.Add(new CountriesView(_view, Form, _canWrite));
    }
}
