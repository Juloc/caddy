using System.Globalization;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>One number of a rule: its name in the texts, its setting, its default and the range the setting's own rule accepts (the rule of the setting decides; this only says how the field looks).</summary>
internal sealed record RuleNumber(string Name, string Key, int Default, int Min, int Max)
{
    /// <summary>The place of the number in the sentence of its rule (<c>{perMinute}</c>): the name in camel case, as the texts of 0.x wrote it.</summary>
    public string Placeholder => string.Concat(Name.Split('_').Select((w, i) => i == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
}

/// <summary>A rule as the page shows it: the limiter (the guard module, always refuses with 429) and the four rules of the rating (suggest or block). Its switch is a setting; its numbers are the fields of its sentence.</summary>
internal sealed record RuleDef(string Key, string Icon, string On, RuleNumber[] Numbers)
{
    public bool IsLimiter => Key == "limiter";
    public string ActionKey => ProtectionSettings.ActionKey(Key);
    public string MinutesKey => ProtectionSettings.MinutesKey(Key);

    public static readonly RuleDef[] All =
    [
        new("limiter", "bolt", "guard.enabled", [new("requests", "guard.requests", 300, 120, 100000), new("burst", "guard.burst", 60, 30, 100000)]),
        new("rate", "activity", "protection.rate.enabled", [new("per_minute", "protection.rate.perMinute", 400, 60, 100000), new("minutes", "protection.rate.minutes", 3, 2, 10)]),
        new("errors", "alert", "protection.errors.enabled", [new("min_requests", "protection.errors.minRequests", 40, 20, 10000), new("percent", "protection.errors.percent", 80, 50, 100)]),
        new("scanner", "search", "protection.scanner.enabled", [new("hits", "protection.scanner.hits", 5, 3, 1000)]),
        new("agent", "eye-off", "protection.agent.enabled", [new("min_requests", "protection.agent.minRequests", 20, 10, 10000)]),
    ];

    public const string WindowKey = "guard.window", WindowDefault = "1m";
    public static readonly string[] Windows = ["30s", "1m", "5m"];
    public static readonly int[] Minutes = [15, 60, 360, 1440];

    public static RuleDef? Of(string? key) => All.FirstOrDefault(r => r.Key == key);
}

/// <summary>Reading the stored settings (JSON by key) as the page needs them.</summary>
internal static class StoredRules
{
    public static int Int(IReadOnlyDictionary<string, string> stored, string key, int def) => stored.TryGetValue(key, out var json) && int.TryParse(json, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : def;

    public static string Text(IReadOnlyDictionary<string, string> stored, string key, string def)
    {
        if (!stored.TryGetValue(key, out var json)) return def;
        try { return JsonSerializer.Deserialize<string>(json) ?? def; } catch (JsonException) { return def; }
    }

    public static bool On(IReadOnlyDictionary<string, string> stored, string key) => !stored.TryGetValue(key, out var json) || json != "false";

    public static string[] List(IReadOnlyDictionary<string, string> stored, string key)
    {
        try { return stored.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<string[]>(json) ?? [] : []; } catch (JsonException) { return []; }
    }

    public static bool Blocks(IReadOnlyDictionary<string, string> stored, RuleDef rule) => Text(stored, rule.ActionKey, "suggest") == "block";
}

/// <summary>
/// The rules of protection as a table: the rule, when it fires (a sentence with its numbers), what it then does, how many addresses it hit today, and a switch. A row leads to the page of the rule, where its numbers, its action and its length are changed with a Save button
/// (0.x saved each change at once). One call, one trip.
/// </summary>
[Page("/protection/rules", "protection.read")]
[Budget(Calls = 5, Trips = 6)]
public sealed class ProtectionRulesPage(ReadRules read, ReadShield shield, ReadRefusedBy refusedBy) : Page
{
    private RulesData _data = null!;
    private ShieldView? _shield;
    private RefusedByData _listsRefused = new("today", []), _countriesRefused = new("today", []);
    private bool _canWrite, _canShield;
    private string _here = "/protection/rules";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        _canShield = c.Allows("shield.write");
        _here = c.Here;
        var result = await c.Run(read, default(None));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        // the block lists and the countries are sections of this page (user test C5); what they show is the shield's own read, and the numbers are a nicety
        var held = await c.Run(shield, default(None));
        if (!held.Ok) return;
        _shield = held.Value;
        var span = c.Query(BackSpans.Param);
        if (await c.Run(refusedBy, new RefusedByIn("list", span)) is { Ok: true } lists) _listsRefused = lists.Value;
        if (await c.Run(refusedBy, new RefusedByIn("country", span)) is { Ok: true } countries) _countriesRefused = countries.Value;
    }

    private void Name(ref Html h, RuleDef r)
    {
        h.Open(Tag.Span); h.Class("rt-host"u8);
        h.Open(Tag.Span); h.Class("rt-icon"u8); Icon.Write(ref h, r.Icon); h.Close(Tag.Span);
        h.Open(Tag.Strong); h.T("pr.name." + r.Key); h.Close(Tag.Strong);
        h.Close(Tag.Span);
    }

    private void When(ref Html h, RuleDef r)
    {
        h.Open(Tag.Span); h.Class("pr-sentence"u8);
        var values = new List<(string, string)>(r.Numbers.Length + 1);
        foreach (var n in r.Numbers) values.Add((n.Placeholder, ProtectionWords.Number(StoredRules.Int(_data.Stored, n.Key, n.Default))));
        if (r.IsLimiter)
        {
            var window = StoredRules.Text(_data.Stored, RuleDef.WindowKey, RuleDef.WindowDefault);
            values.Add(("window", h.Texts.TryGet("pr.win." + window, out var words) ? System.Text.Encoding.UTF8.GetString(words) : window));   // "minute", "5 minutes"
        }
        h.T("pr.when." + r.Key, [.. values]);
        h.Close(Tag.Span);
    }

    private void Then(ref Html h, RuleDef r)
    {
        if (r.IsLimiter) { Chip(ref h, "", "pr.then.limiter", 0); return; }
        if (StoredRules.Blocks(_data.Stored, r)) Chip(ref h, "danger", null, Math.Clamp(StoredRules.Int(_data.Stored, r.MinutesKey, ProtectionSettings.DefaultAutoMinutes), 1, ProtectionSettings.MaxAutoMinutes));
        else Chip(ref h, "", "pr.then.suggest", 0);
    }

    private static void Chip(ref Html h, string kind, string? key, int blockMinutes)
    {
        h.Open(Tag.Span); h.Class("badge"u8); if (kind.Length > 0) h.Class(kind);
        if (key is not null) h.T(key);
        else { h.T("pr.then.block_pre"); h.Text(" "); ProtectionWords.Minutes(ref h, blockMinutes); }
        h.Close(Tag.Span);
    }

    private void Today(ref Html h, RuleDef r) => h.Number(_data.Today.TryGetValue(r.Key, out var n) ? n : 0);

    private void Buttons(ref Html h, RuleDef r)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("quiet"u8); h.Class("icon-only"u8);
        h.Set(Attr.Href, "/protection/rules/" + r.Key); h.AttrT(Attr.AriaLabel, "rt.edit"); h.AttrT(Attr.Title, "rt.edit");
        Icon.Write(ref h, Ic.Edit);
        h.Close(Tag.A);
    }

    public override void Define(PageBody page)
    {
        ProtectionFrame.Add(page, ProtectionFrame.Rules);
        page.Add(new Deferred("/protection/guard", 40));
        var here = _here;
        page.Add(new Table<RuleDef>(RuleDef.All, [
            new("pr.col.rule", Name) { Link = static (ref Html h, RuleDef r) => h.Set(Attr.Href, "/protection/rules/" + r.Key) },
            new("pr.col.when", When) { OwnLine = true },
            new("pr.col.then", Then),
            new("pr.col.today", Today) { End = true, PhoneHide = true },
        ], "pr.tab.rules")
        {
            LabelKey = "pr.tab.rules",
            Actions = Buttons,
            Active = _canWrite ? TableActive<RuleDef>.ByKey("rt.active", r => StoredRules.On(_data.Stored, r.On), static r => r.Key, "/protection/rules/", "/active", here) : null,
        });
        // the guard's other setting: the proxies in front of this one, whose X-Forwarded-For it believes (the page that changes it is its own)
        var proxies = StoredRules.List(_data.Stored, ProtectionSettings.GuardTrusted);
        var card = new List<IComponent>
        {
            proxies.Length == 0 ? new El(Tag.P, new T("pr.proxies.none")).Class("muted") : new El(Tag.P, new Text(string.Join(", ", proxies))).Class("mono"),
            new El(Tag.P, new T("pr.proxies.text")).Class("pr-note"),
        };
        if (_canWrite) card.Add(new El(Tag.Div, new LinkButton("/protection/proxies", "pr.proxies.edit", ButtonKind.Neutral) { IconName = Ic.Edit }).Class("form-actions"));
        page.Add(new Card("pr.proxies.title", [.. card]));
        if (_shield is not { } view) return;
        var canShield = _canShield;
        page.Add(new ShieldStyle());
        var lists = new List<IComponent>();
        if (view.ApplyBlocked) lists.Add(new Notice("warn", new T("sh.apply_blocked")));
        lists.Add(new ListsCard(view.Lists, Form, canShield));
        lists.Add(new RefusedCard(_listsRefused, "/protection/rules", RefusedCard.Lists));
        page.Add(new PageSection("lists", null, null, [.. lists]));
        page.Add(new PageSection("countries", null, null, new CountriesCard(view, Form, canShield), new RefusedCard(_countriesRefused, "/protection/rules", RefusedCard.Countries)));
    }
}

/// <summary>The switch of a rule's row (the rule's own name is its key in the address): <c>active=1</c> turns it on, <c>0</c> off, and <c>next</c> is the page the person was on. No page of its own (a get answers 405).</summary>
[Page("/protection/rules/{key}/active", "protection.write", PostOnly = true, MaxBody = 4096)]
public sealed class ProtectionRuleActivePage(SaveProtectionSettings save) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (RuleDef.Of(c.Route("key")) is not { } rule) return PageResult.Fail(Error.NotFound());
        var result = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(rule.On, form.Get("active") == "1")]));
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/protection/rules", rule.IsLimiter ? "pr.limiter_saved" : "hint.saved") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// One rule (0.x: the big dialog of a row): its switch, its numbers, for a rule of the rating its action (only suggest, or block for a chosen time) and, for the scanner, its own paths; and on the right what it hit today. Saved with the button. The settings'
/// rules check every value (a number out of its range, a path that is no path) and each wrong field is named (FORM-02).
/// </summary>
[Page("/protection/rules/{key}", "protection.read", MaxBody = 8192)]
public sealed class ProtectionRulePage(ReadRule read, SaveProtectionSettings save) : Page
{
    private RuleData _data = null!;
    private RuleDef _rule = null!;
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("protection.write");
        if (RuleDef.Of(c.Route("key")) is not { } rule) { c.Fail(Error.NotFound()); return; }
        _rule = rule;
        var result = await c.Run(read, new RuleIn(rule.Key));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    private static List<SettingField> Fields(RuleDef rule)
    {
        var fields = rule.Numbers.Select(n => SettingField.Number(n.Key, "pr.f." + rule.Key + "." + n.Name, n.Min, n.Max, n.Default)).ToList();
        if (rule.IsLimiter) fields.Add(SettingField.OneOf(RuleDef.WindowKey, "pr.f.window", [.. RuleDef.Windows.Select(w => new Choice(w, "pr.win." + w))], RuleDef.WindowDefault));
        return fields;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (RuleDef.Of(c.Route("key")) is not { } rule) return PageResult.Fail(Error.NotFound());
        var (input, error) = SettingsGroup.Read(form, Fields(rule));
        var changes = new List<SettingChange>(input?.Changes ?? []);
        var wrong = new Dictionary<string, string>(error?.Fields ?? new Dictionary<string, string>());
        changes.Add(SettingChange.Flag(rule.On, form.Get("enabled") == "1"));
        if (!rule.IsLimiter)
        {
            var block = form.Get(rule.ActionKey) == "block";
            changes.Add(block ? SettingChange.Text(rule.ActionKey, "block") : SettingChange.Reset(rule.ActionKey));
            var minutes = form.Get(rule.MinutesKey);
            if (block && (!int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out var m) || !RuleDef.Minutes.Contains(m))) wrong[rule.MinutesKey] = Validator.NotValid;
            else changes.Add(block && int.Parse(minutes, CultureInfo.InvariantCulture) != ProtectionSettings.DefaultAutoMinutes ? new SettingChange(rule.MinutesKey, minutes) : SettingChange.Reset(rule.MinutesKey));
        }
        if (rule.Key == "scanner")
        {
            var lines = form.Get(ProtectionSettings.ScannerExtra).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            changes.Add(lines.Length == 0 ? SettingChange.Reset(ProtectionSettings.ScannerExtra) : new SettingChange(ProtectionSettings.ScannerExtra, JsonSerializer.Serialize(lines)));
        }
        if (wrong.Count > 0) return FormFail.Of(new Error(ErrorKind.Invalid, "invalid", "Please check the marked fields.", wrong));
        var result = await c.Run(save, new SaveSettingsInput(changes));
        return result.Ok ? PageResult.Redirect("/protection/rules", rule.IsLimiter ? "pr.limiter_saved" : "hint.saved") : FormFail.Of(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("pr.name." + _rule.Key).Back("/protection/rules");
        page.Add(new ProtectionStyle());
        page.Layout("stack");
        var s = _data.Stored;
        var controls = new List<IComponent> { new FormSwitch("enabled", "pr.f.enabled", Form, StoredRules.On(s, _rule.On)) };
        foreach (var n in _rule.Numbers)
            controls.Add(new FormControl(n.Key, "pr.f." + _rule.Key + "." + n.Name, Form, ControlKind.Number, start: ProtectionWords.Number(StoredRules.Int(s, n.Key, n.Default))).Range(ProtectionWords.Number(n.Min), ProtectionWords.Number(n.Max)).Hints(inputmode: "numeric"));
        if (_rule.IsLimiter)
        {
            controls.Add(new FormSelect(RuleDef.WindowKey, "pr.f.window", Form, [.. RuleDef.Windows.Select(w => new Choice(w, "pr.win." + w))], StoredRules.Text(s, RuleDef.WindowKey, RuleDef.WindowDefault)));
            controls.Add(new El(Tag.P, new T("pr.limiter.then")).Class("pr-note"));
        }
        else
        {
            if (_rule.Key == "scanner")
                controls.Add(new FormControl(ProtectionSettings.ScannerExtra, "prot.extra_paths", Form, ControlKind.Multiline, start: string.Join('\n', StoredRules.List(s, ProtectionSettings.ScannerExtra))).Placeholder("pr.extra_paths.ph").Raw());
            if (_rule.Key == "agent") controls.Add(new El(Tag.P, new T("pr.agent.tools")).Class("pr-note"));
            controls.Add(new ChoiceTiles(_rule.ActionKey, "pr.col.then", Form, [new Tile("suggest", "pr.then.only", "pr.then.only_line"), new Tile("block", "pr.then.block_tile", "pr.then.block_line")], StoredRules.Blocks(s, _rule) ? "block" : "suggest"));
            var minutes = StoredRules.Int(s, _rule.MinutesKey, ProtectionSettings.DefaultAutoMinutes);
            controls.Add(new FormSelect(_rule.MinutesKey, "pr.duration", Form, [.. RuleDef.Minutes.Select(m => new Choice(ProtectionWords.Number(m), "pr.dur." + m))], RuleDef.Minutes.Contains(minutes) ? ProtectionWords.Number(minutes) : "60"));
        }
        if (_canWrite) controls.Add(new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }, new LinkButton("/protection/rules", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("form-actions"));
        page.Add(new Card(null, new Form("/protection/rules/" + _rule.Key, [.. controls])));
        page.Add(new RuleHits(_data.Hits));
    }
}

/// <summary>What a rule hit today, for the page of the rule: the addresses with what became of them.</summary>
internal sealed class RuleHits(IReadOnlyList<RuleHit1> hits) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("panel"u8); h.Class("pr-hits"u8);
        h.Open(Tag.H3); h.Class("section-title"u8); h.T("pr.hit.title"); h.Close(Tag.H3);
        if (hits.Count == 0) { h.Open(Tag.P); h.Class("pr-note"u8); h.T("pr.hit.none"); h.Close(Tag.P); h.Close(Tag.Section); return; }
        h.Open(Tag.Ul); h.Class("pr-hit-list"u8);
        foreach (var x in hits)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Span); h.Class("mono"u8); h.Text(x.Address); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("muted"u8); h.T(x.What == "blocked" ? "pr.hit.blocked" : x.What == "suggested" ? "pr.hit.suggested" : "pr.hit.limited"); if (x.At is { } at) { h.Text(" · "); h.Ago(at); } h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }
}
