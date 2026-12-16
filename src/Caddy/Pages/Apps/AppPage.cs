using Base.Core;
using Base.Ui;
using Caddy.Apps;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// One app of the family: what it may do, its routes with their states (the reason of a refusal with it) and its last calls to the door (<c>ap.calls</c>), "New key" and "Edit" at the head. One service call (the grant, its routes with the certificate and the twin
/// in the live revision, the hosts it was refused and the calls come in one trip); at most a hundred routes, fifty refused hosts and twenty calls are shown.
/// </summary>
[Page("/apps/{id:guid}", "apps.manage")]
public sealed class AppPage(ReadApp read) : Page
{
    private AppDetail _app = null!;
    private bool _allCalls;
    private const int FewCalls = 3;

    private static readonly Column<AppRoute>[] RouteColumns =
    [
        new("ap.col.host", static (ref Html h, AppRoute r) => { h.Open(Tag.Code); h.Text(r.Host); h.Close(Tag.Code); }),
        new("ap.mode", static (ref Html h, AppRoute r) => { Badge.Write(ref h, r.Protected ? "ap.mode.protected" : "ap.mode.public", ""); if (r.Home) { h.Text(" "); Badge.Write(ref h, "rt.home", ""); } }) { From = ColumnFrom.M, PhoneHide = true },
        new("ap.col.state", static (ref Html h, AppRoute r) => StateBadge(ref h, r)) { OwnLine = true },
        new("ap.col.since", static (ref Html h, AppRoute r) => { h.Ago(r.Since); }) { From = ColumnFrom.M, PhoneHide = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _allCalls = c.Query("calls") == "all";
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _app = result.Value;
    }

    /// <summary>A text of the app by key, or the plain word when there is none (a state or a call the texts do not know is shown as it came, as text).</summary>
    private static void TextOr(ref Html h, string key, string fallback) { if (!h.TryT(key)) h.Text(fallback); }

    private static string Tone(string state) => state switch { AppStates.Active => "ok", AppStates.Refused => "danger", _ => "warn" };

    /// <summary>The state as the base's badge; the reason of a refusal stands after it as its own words (a badge holds one text key).</summary>
    private static void StateBadge(ref Html h, AppRoute r)
    {
        Badge.Write(ref h, "ap.state." + r.State, Tone(r.State));
        if (r.State == AppStates.Refused && r.Reason is { } why) { h.Text(" "); h.Open(Tag.Span); h.Class("muted"u8); TextOr(ref h, "ap.reason." + why, why); h.Close(Tag.Span); }
    }

    /// <summary>The calls of the door as they are written in the audit, and the key of their words (a key cannot hold a slash or a brace).</summary>
    private static string? CallKey(string call) => call switch { "PUT /routes/{host}" => "ap.call.put", "GET /routes/{host}" => "ap.call.get", "GET /routes" => "ap.call.list", "GET /grant" => "ap.call.grant", "GET /proposal/{app}" => "ap.call.proposal", "DELETE /routes/{host}" => "ap.call.delete", "PUT /routes/{host}/maintenance" => "ap.call.maintenance", _ => null };

    private static void CallTitle(ref Html h, AuditRow a)
    {
        // a maintenance call carries the label the app sent after " · " (for the audit only, section 15)
        var cut = a.Call.IndexOf(" · ", StringComparison.Ordinal);
        var call = cut < 0 ? a.Call : a.Call[..cut];
        if (CallKey(call) is { } key) h.T(key); else h.Text(a.Call);
        if (cut >= 0 && CallKey(call) is not null) { h.Text(" · "); h.Text(a.Call[(cut + 3)..]); }
        if (a.Host is { } host) { h.Text(" · "); h.Open(Tag.Code); h.Text(host); h.Close(Tag.Code); }
    }

    private static void ResultText(ref Html h, AuditRow a)
    {
        var colon = a.Result.IndexOf(':');
        var head = colon < 0 ? a.Result : a.Result[..colon];
        TextOr(ref h, "ap.res." + head, head);
        if (colon >= 0) { var tail = a.Result[(colon + 1)..]; h.Text(" · "); TextOr(ref h, "ap.reason." + tail, tail); }
    }

    private static bool Bad(AuditRow a) => a.Result.StartsWith("unauthorized", StringComparison.Ordinal) || a.Result.StartsWith("rate_limited", StringComparison.Ordinal) || a.Result.StartsWith("refused", StringComparison.Ordinal);

    /// <summary>One call as a row of the base's list: what was asked and for which name, the result on the second line, when at the right.</summary>
    private sealed class CallRow(AuditRow a) : IComponent
    {
        public void Write(ref Html h) => new Base.Ui.ListRow(null, new Part(static (ref Html w, AuditRow x) => CallTitle(ref w, x), a), new Part(static (ref Html w, AuditRow x) => ResultText(ref w, x), a), new Part(static (ref Html w, AuditRow x) => w.Ago(x.At), a)) { Danger = Bad(a) }.Write(ref h);
    }

    private sealed class Part(Cell<AuditRow> cell, AuditRow row) : IComponent
    {
        public void Write(ref Html h) => cell(ref h, row);
    }

    public override void Define(PageBody page)
    {
        var g = _app.Grant;
        page.TitleOf(g.Label).SubOf(g.Name).Back("/apps").Layout("stack cx-title");
        page.Action(new LinkButton($"/apps/{g.Id}/key", "ap.new_key", ButtonKind.Tonal) { IconName = Ic.Key });
        page.Action(new LinkButton($"/apps/{g.Id}/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit });
        if (!g.Enabled) page.Add(new Notice("warn", new T("ap.is_off")));
        if (_app.Blocked && g.Waiting > 0) page.Add(new Notice("warn", new T("ap.blocked")));
        page.Add(new Card("ap.may", new AppMay(g, true, false, (_app.NewNamesToday, _app.ChangesToday)), new FoldCard("ap.technical", new AppMay(g, false, true))));
        page.Add(new El(Tag.H2, new T("ap.routes")).Class("section-title"));
        page.Add(new Table<AppRoute>(_app.Routes, RouteColumns, "ap.no_routes") { LabelKey = "ap.routes", Empty = new EmptyState(Ic.Globe, "ap.no_routes") });
        if (_app.MoreRoutes) page.Add(new Notice("", new Say("ap.more_routes", ("n", ReadApp.MaxRoutes.ToString()))));
        // the card carries the heading "Last calls of the app" once; with no calls it holds the empty state
        var shown = _allCalls ? _app.Audit : [.. _app.Audit.Take(FewCalls)];
        page.Add(new Card("ap.calls", shown.Count == 0 ? (IComponent)new EmptyState(Ic.Inbox, "ap.no_calls") : new RowList([.. shown.Select(a => new CallRow(a))])));
        if (!_allCalls && _app.Audit.Count > FewCalls) page.Add(new El(Tag.Div, new LinkButton($"/apps/{g.Id}?calls=all", "ap.calls_all", ButtonKind.Quiet) { IconName = Ic.List }).Class("form-actions"));
    }

    /// <summary>The facts of the grant, in the card of the page.</summary>
    private sealed class AppMay(GrantView g, bool basics, bool technical, (int NewNames, int Changes)? today = null) : IComponent
    {
        public void Write(ref Html h) => AppsPage.May(ref h, g, basics, technical, today);
    }
}
