using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The page of one revision, which is where an apply ends (and where the history leads): how it went in words, its steps with their states (queued, run, ok, failed; the rollback when there was one), what it changed, and the ways on: review again after
/// a failure, go back to the state before, or refresh while it still runs. An apply that runs longer than a request waits is shown as it is at load with a plain "refresh" link: the page works without script and without a live channel.
/// </summary>
[Page("/apply/{id:guid}", "proxy.read")]
public sealed class ApplyOutcomePage(ReadRevisionPage read, TextCatalog catalog) : Page
{
    private RevisionPage _data = null!;
    private string _title = "";
    private bool _canApply;

    public override async ValueTask Load(PageContext c)
    {
        _canApply = c.Allows("proxy.apply");
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        // the heading is the revision's reason, which the app may store as data: said in the reader's language here, since Define has no texts
        _title = Title(catalog.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage), _data.Revision);
    }

    public override void Define(PageBody page)
    {
        var r = _data.Revision;
        page.TitleOf(_title).Back("/routes/history").Layout("narrow stack");
        page.Add(new Card(null, new Outcome(r, _data.Steps)));
        page.Add(new Card("apply.steps", new ApplyStepsView.Steps(ApplyStepsView.Of(r, _data.Steps))));
        if (r.Changes is { Count: > 0 } changes) page.Add(new Card("apply.changes", new ChangeWords.Lines(changes, "apply.none.text", 100)));
        page.Add(new Card(null, new Facts(r, _data.IsLive)));
        List<IComponent> buttons = [];
        if (r.State == "applying") buttons.Add(new LinkButton("/apply/" + r.Id, "apply.refresh", ButtonKind.Primary) { IconName = Ic.Refresh });
        else if (_canApply && r.State is not "applied") buttons.Add(new LinkButton("/apply", "apply.again", ButtonKind.Primary) { IconName = Ic.Refresh });
        // "back to the state before": the data of the applied revision before this one is wanted again (a preview first, like any apply)
        if (_canApply && r.State == "applied" && r.Kind != "adopt" && _data.PreviousApplied is { } before)
            buttons.Add(new LinkButton("/apply/back/" + before, "apply.back_before", ButtonKind.Tonal) { IconName = Ic.Left });
        buttons.Add(new LinkButton("/routes/history", "common.back", ButtonKind.Quiet));
        page.Add(new El(Tag.Div, [.. buttons]).Class("cluster"));
    }

    private static string Title(TextSet texts, Revision r) => r.Reason.Length > 0 && RevisionWords.Reason(texts, r.Reason) is { Length: > 0 } reason ? reason : r.Changes is { Count: 1 } one ? one[0].Subject : r.Id.ToString("N")[^8..];

    /// <summary>How it went: a notice by state, the certificates that are still pending, and the reason of a refusal or a failure.</summary>
    private sealed class Outcome(Revision r, IReadOnlyList<RevisionStep> steps) : IComponent
    {
        public void Write(ref Html h)
        {
            var pending = steps.FirstOrDefault(s => s.Name == "verify")?.Detail?["pending"]?.GetValue<int>() ?? 0;
            var kind = r.State switch { "applied" => pending > 0 ? "warn" : "ok", "applying" => "", "rejected" or "rolled_back" => "warn", _ => "danger" };
            h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
            h.Open(Tag.Div); h.Class("notice"u8); if (kind.Length > 0) h.Class(kind); h.Set(Attr.Role, kind == "danger" ? "alert" : "status");
            Icon.Write(ref h, kind switch { "ok" => Ic.CheckCircle, "warn" or "danger" => Ic.Alert, _ => Ic.Refresh });
            h.Open(Tag.Div); h.Class("notice-text"u8);
            if (r.State == "applied" && pending > 0) h.Plural("apply.outcome.certs_pending", pending);
            else h.T("apply.outcome." + (r.State == "applying" ? "running" : r.State));
            h.Close(Tag.Div); h.Close(Tag.Div);
            if (r.State != "applied" && (r.ErrorCode is not null || r.ErrorDetail is not null))
            {
                h.Open(Tag.P); h.Class("muted"u8); h.Class("pre"u8);
                if (r.ErrorCode is null || !h.TryT("err." + r.ErrorCode)) { if (r.ErrorCode is not null) h.Text(r.ErrorCode); }
                if (r.ErrorDetail is { Length: > 0 } detail) { h.Text(": "); h.Text(detail); }
                h.Close(Tag.P);
            }
            h.Close(Tag.Div);
        }
    }

    private sealed class Facts(Revision r, bool live) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Dl); h.Class("facts"u8);
            h.Open(Tag.Dt); h.T("history.state"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.T("rev.state." + r.State);
            if (live) { h.Text(" "); h.Open(Tag.Span); h.Class("ap-live"u8); h.T("rt.live_now"); h.Close(Tag.Span); }
            h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("routes_history.when"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.Moment(r.CreatedAt); h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("history.who"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.Text(RevisionWords.Actor(h.Texts, r.ActorName)); h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("history.kind"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); if (!h.TryT("rev.kind." + r.Kind)) h.Text(r.Kind); h.Close(Tag.Dd);
            h.Close(Tag.Dl);
        }
    }
}
