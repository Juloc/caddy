using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The page of an apply before it is made (0.x: a dialog that ran the steps in place): what will change in words, the warnings, and a part, written with the page, with what only the proxy can say (whether it answers, whether it runs something
/// else, the technical change). "Apply" posts the digest of what was shown; the answer is the page of the revision that was made. A change that was made after the look is refused by the engine (<c>apply.changed_since_preview</c>) and the page shows the new state.
/// The page itself asks the proxy nothing; the part does, on this machine, and is cut off after 2 s into one error line.
/// </summary>
public abstract class ApplyPreviewBase(PlanApply plan, StartApply start, DropPending drop) : Page
{
    /// <summary>The revision to go back to; null for the saved state.</summary>
    protected abstract Guid? BackTo(PageContext c);

    protected abstract string Action(Guid? back);

    protected abstract string TitleKey { get; }

    protected abstract string BackHref { get; }

    private ApplyPlan _plan = new("", [], []);
    private Error? _invalid, _refused;
    private Guid? _back;
    private string _live = "/apply/live";

    public override async ValueTask Load(PageContext c)
    {
        _back = BackTo(c);
        _live = _back is { } id ? "/apply/live?back=" + id : "/apply/live";
        var result = await c.Run(plan, new PlanIn(_back));
        if (result.Ok) { _plan = result.Value; return; }
        // an entry that is not valid is something to read, not an error of the request: it names every wrong field
        if (result.Error!.Fields is { Count: > 0 }) _invalid = result.Error; else c.Fail(result.Error);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _back = BackTo(c);
        // "Verwerfen" in a line: that one change goes, the window comes again with what is left (the way back to a revision has nothing to drop)
        if (form.Get("do") == "drop" && _back is null && Guid.TryParse(form.Get("id"), out var one))
        {
            var dropped = await c.Run(drop, new DropIn(one));
            // the window stays: it comes again with what is left (a redirect would close it)
            if (dropped.Ok) { await Load(c); return PageResult.Render(200); }
            _refused = dropped.Error;
            await Load(c);
            return PageResult.Render(dropped.Error!.Status);
        }
        var started = await c.Run(start, new StartApplyIn(form.Get("expect"), form.Get("acceptDrift") == "1", _back));
        if (started.Ok)
            return started.Value.RevisionId is { } id ? PageResult.Redirect("/apply/" + id) : PageResult.Redirect("/routes", "apply.outcome.no_changes");
        // refused before anything was changed (a difference at the proxy to accept, another apply, the data changed since the look, the proxy does not answer): the page again, with the reason and the data as they are now
        _refused = started.Error;
        await Load(c);
        return PageResult.Render(started.Error!.Status);
    }

    public override void Define(PageBody page)
    {
        var rows = _plan.Rows ?? [];
        var count = _plan.Changes.Count;
        var title = TitleKey != "apply.title" || count == 0 ? TitleKey : count == 1 ? "apply.window.one" : "apply.window.many";
        page.Title(TitleKey);     // the address alone: the window carries the number
        List<IComponent> body = [];
        if (_invalid is not null && InvalidPlan.NoSignInAddress(_invalid))
        {
            // one cause for all of them, and one step that mends it: no list of fields
            page.AddDialog(new DialogCard(TitleKey, BackHref, [new Notice("danger", new T("apply.no_address")), new Muted("apply.no_address.text")], [],
                [new LinkButton(BackHref, "common.close", ButtonKind.Quiet) { IconName = Ic.X }, new LinkButton(InvalidPlan.AddressSetting, "apply.to_address", ButtonKind.Primary) { IconName = Ic.Settings }]));
            return;
        }
        if (_invalid is not null)
        {
            page.AddDialog(new DialogCard(TitleKey, BackHref, [new Notice("danger", new T("apply.invalid")), new InvalidFields(_invalid.Fields)], [], [new LinkButton(BackHref, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
            return;
        }
        if (_plan.Opened is { Count: > 0 } opened)
        {
            // every one is named: the first ten in the sentence, the rest in a list that folds open
            body.Add(new Notice("danger", new Say("apply.opens", ("hosts", string.Join(", ", opened.Take(10).Select(static o => o.Address))))));
            if (opened.Count > 10) body.Add(new FoldCard("apply.opens_more", [.. opened.Skip(10).Select(static o => (IComponent)new Muted(new Text(o.Address)))]) { Quiet = true });
        }
        if (_refused is not null) body.Add(new Notice(_refused.Code == "apply.drift" ? "warn" : "danger", new ErrorLine(_refused)));
        var drift = _refused?.Code == "apply.drift";
        var back = _back is not null;
        body.Add(new PendingList(rows, !back, "/apply"));
        body.Add(new ChangeWords.Warnings(_plan.Warnings, count > 0));
        List<IComponent> fields = [new HiddenField("expect", _plan.Digest)];
        if (drift) fields.Add(new Notice("warn", new T("apply.drift")));
        if (drift) fields.Add(new FormCheck("acceptDrift", "apply.drift_accept", Form));
        body.Add(new Form(Action(_back), [.. fields]) { Id = "apply-form" });
        // the technical text, and what only the proxy can say, are behind "Technik"
        body.Add(new Deferred(_live, 80, 120));
        List<IComponent> end = [];
        if (!back && rows.Any(static r => r.CanDrop)) end.Add(new LinkButton("/apply/discard", "apply.drop_all", ButtonKind.QuietDanger) { IconName = Ic.Trash });
        end.Add(new Button("apply.apply", count > 0 ? ButtonKind.Primary : ButtonKind.Tonal) { FormId = "apply-form", IconName = Ic.Check });
        var card = new DialogCard(title, BackHref, [.. body], [], [.. end]) { TitleValues = [("n", count.ToString(System.Globalization.CultureInfo.InvariantCulture))] };
        page.AddDialog(card);
    }
}

/// <summary>"Alle verwerfen": asked once, then every waiting change of a route goes (<see cref="DropPending"/>); what belongs to a domain, a provider or an app stays and the window shows it.</summary>
[Page("/apply/discard", "proxy.apply", MaxBody = 4096)]
public sealed class ApplyDiscardPage(PlanApply plan, DropPending drop) : Page
{
    private int _n;
    private Error? _refused;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(plan, new PlanIn(null));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _n = result.Value.Rows?.Count(static r => r.CanDrop) ?? 0;
        if (_n == 0 && c.Request.Method == "GET") c.Redirect("/apply");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var dropped = await c.Run(drop, new DropIn());
        if (dropped.Ok) return PageResult.Redirect("/routes", "apply.dropped");
        _refused = dropped.Error;
        await Load(c);
        return PageResult.Render(dropped.Error!.Status);
    }

    public override void Define(PageBody page) => page.Title("apply.discard.title").AddDialog(new ConfirmDialog("apply.discard.title",
        [new Muted(new Say("apply.discard.text", ("n", _n.ToString(System.Globalization.CultureInfo.InvariantCulture))))], "apply.drop_all", "/apply/discard", "/apply", problem: _refused));
}

/// <summary>Apply the saved state.</summary>
[Page("/apply", "proxy.apply", MaxBody = 4096)]
public sealed class ApplyPage(PlanApply plan, StartApply start, DropPending drop) : ApplyPreviewBase(plan, start, drop)
{
    protected override Guid? BackTo(PageContext c) => null;
    protected override string Action(Guid? back) => "/apply";
    protected override string TitleKey => "apply.title";
    protected override string BackHref => "/routes";
}

/// <summary>"Back to this one": the same page for the data of an earlier revision (a route that was open then is open again at once, so it is shown first).</summary>
[Page("/apply/back/{id:guid}", "proxy.apply", MaxBody = 4096)]
public sealed class ApplyBackPage(PlanApply plan, StartApply start, DropPending drop) : ApplyPreviewBase(plan, start, drop)
{
    protected override Guid? BackTo(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;
    protected override string Action(Guid? back) => "/apply/back/" + back;
    protected override string TitleKey => "history.back_title";
    protected override string BackHref => "/routes/history";
}

/// <summary>Why a plan cannot be built, where the pages say more than "not valid".</summary>
internal static class InvalidPlan
{
    /// <summary>The card of the proxy's settings where the app's own address is typed.</summary>
    public const string AddressSetting = "/settings/proxy#gate";

    /// <summary>Whether nothing is wrong but that routes ask for the sign-in and the app does not know its own address (<c>gate.appUrl</c>): the proxy would not know where to send people.</summary>
    public static bool NoSignInAddress(Error error) => error.Fields is { Count: > 0 } f && f.Values.All(static code => code == "gate.not_configured");
}

/// <summary>A reason of the server in the language of the request: the text of its code, else its own words.</summary>
internal sealed class ErrorLine(Error error) : IComponent
{
    public void Write(ref Html h)
    {
        if (!h.TryT("err." + error.Code)) h.Text(error.Message);
    }
}

/// <summary>The wrong fields of a plan that cannot be built, one line each ("label: not valid"): the keys of the server are <c>routes.&lt;id&gt;.label</c>, so the line says the field and its problem.</summary>
internal sealed class InvalidFields(IReadOnlyDictionary<string, string>? fields) : IComponent
{
    public void Write(ref Html h)
    {
        if (fields is null) return;
        var rows = new List<IComponent>();
        foreach (var (field, code) in fields)
        {
            if (rows.Count == 50) break;                    // a thousand wrong entries are not a page of a thousand lines (PERF-01)
            var name = field[(field.LastIndexOf('.') + 1)..]; var why = code;
            rows.Add(new ListRow(new Lead(Ic.Alert), new Markup((ref Html w) =>
            {
                w.Text(name); w.Text(": ");
                if (!w.TryT("form.error." + why)) w.TryT("form.error.invalid");
            }), null));
        }
        new RowList(rows).Write(ref h);
        var more = fields.Count - 50;
        if (more > 0) new Muted(new Markup((ref Html w) => w.Plural("apply.more_fields", more))).Write(ref h);
    }
}
