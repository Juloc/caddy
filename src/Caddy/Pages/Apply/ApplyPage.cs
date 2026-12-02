using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The page of an apply before it is made (0.x: a dialog that ran the steps in place): what will change in words, the warnings, and a part that arrives after the page with what only the proxy can say (whether it answers, whether it runs something
/// else, the technical change). "Apply" posts the digest of what was shown; the answer is the page of the revision that was made. A change that was made after the look is refused by the engine (<c>apply.changed_since_preview</c>) and the page shows the new state.
/// The page itself asks the proxy nothing: it is the data and the rules, so it answers fast whatever the proxy does.
/// </summary>
public abstract class ApplyPreviewBase(PlanApply plan, StartApply start) : Page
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
        page.Title(TitleKey).Back(BackHref).Layout("narrow stack");
        if (_invalid is not null)
        {
            page.Add(new Notice("danger", new T("apply.invalid")));
            page.Add(new Card(null, new InvalidFields(_invalid.Fields)));
            return;
        }
        if (_refused is not null) page.Add(new Notice(_refused.Code == "apply.drift" ? "warn" : "danger", new ErrorLine(_refused)));
        var drift = _refused?.Code == "apply.drift";
        page.Add(new Card("apply.changes", new ChangeWords.Lines(_plan.Changes, "apply.none.text"), new ChangeWords.Warnings(_plan.Warnings, _plan.Changes.Count > 0)));
        page.Add(new Deferred(_live, 80, 120));
        List<IComponent> fields = [new HiddenField("expect", _plan.Digest)];
        if (drift) fields.Add(new Notice("warn", new T("apply.drift")));
        if (drift) fields.Add(new FormCheck("acceptDrift", "apply.drift_accept", Form));
        fields.Add(new El(Tag.Div, new Button("apply.apply", _plan.Changes.Count > 0 ? ButtonKind.Primary : ButtonKind.Tonal) { IconName = Ic.Check }, new LinkButton(BackHref, "common.cancel", ButtonKind.Quiet)).Class("cluster"));
        page.Add(new Form(Action(_back), [.. fields]) { Id = "apply-form" });
    }
}

/// <summary>Apply the saved state.</summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the plan reads the saved state and the settings on its own connections.
[Budget(Trips = 16)]
[Page("/apply", "proxy.apply", MaxBody = 4096)]
public sealed class ApplyPage(PlanApply plan, StartApply start) : ApplyPreviewBase(plan, start)
{
    protected override Guid? BackTo(PageContext c) => null;
    protected override string Action(Guid? back) => "/apply";
    protected override string TitleKey => "apply.title";
    protected override string BackHref => "/routes";
}

/// <summary>"Back to this one": the same page for the data of an earlier revision (a route that was open then is open again at once, so it is shown first).</summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the plan reads the saved state and the settings on its own connections.
[Budget(Trips = 16)]
[Page("/apply/back/{id:guid}", "proxy.apply", MaxBody = 4096)]
public sealed class ApplyBackPage(PlanApply plan, StartApply start) : ApplyPreviewBase(plan, start)
{
    protected override Guid? BackTo(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;
    protected override string Action(Guid? back) => "/apply/back/" + back;
    protected override string TitleKey => "history.back_title";
    protected override string BackHref => "/routes/history";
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
        h.Use("p/ApplyPage.css");
        h.Open(Tag.Ul); h.Class("changes"u8);
        var written = 0;
        foreach (var (field, code) in fields)
        {
            if (written++ == 50) break;                    // a thousand wrong entries are not a page of a thousand lines (PERF-01)
            h.Open(Tag.Li); Icon.Write(ref h, Ic.Alert);
            h.Open(Tag.Span);
            var name = field[(field.LastIndexOf('.') + 1)..];
            h.Text(name); h.Text(": ");
            if (!h.TryT("form.error." + code)) h.TryT("form.error.invalid");
            h.Close(Tag.Span); h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (fields.Count > 50) { h.Open(Tag.P); h.Class("muted"u8); h.Plural("apply.more_fields", fields.Count - 50); h.Close(Tag.P); }
    }
}
