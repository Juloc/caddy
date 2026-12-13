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

    private static readonly Column<AppRoute>[] RouteColumns =
    [
        new("ap.col.host", static (ref Html h, AppRoute r) => { h.Open(Tag.Code); h.Text(r.Host); h.Close(Tag.Code); }),
        new("ap.mode", static (ref Html h, AppRoute r) => { h.Open(Tag.Span); h.Class("badge"u8); h.T(r.Protected ? "ap.mode.protected" : "ap.mode.public"); h.Close(Tag.Span); if (r.Home) { h.Text(" "); h.Open(Tag.Span); h.Class("badge"u8); h.T("rt.home"); h.Close(Tag.Span); } }) { From = ColumnFrom.M, PhoneHide = true },
        new("ap.col.state", static (ref Html h, AppRoute r) => StateBadge(ref h, r)) { OwnLine = true },
        new("ap.col.since", static (ref Html h, AppRoute r) => { h.Ago(r.Since); }) { From = ColumnFrom.M, PhoneHide = true },
    ];

    private static readonly Column<AuditRow>[] CallColumns =
    [
        new("ap.col.call", static (ref Html h, AuditRow a) => { CallCell(ref h, a); }),
        new("ap.col.result", static (ref Html h, AuditRow a) => ResultCell(ref h, a)) { OwnLine = true },
        new("ap.col.since", static (ref Html h, AuditRow a) => { h.Ago(a.At); }) { From = ColumnFrom.M, PhoneHide = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _app = result.Value;
    }

    /// <summary>A text of the app by key, or the plain word when there is none (a state or a call the texts do not know is shown as it came, as text).</summary>
    private static void TextOr(ref Html h, string key, string fallback) { if (!h.TryT(key)) h.Text(fallback); }

    private static string Tone(string state) => state switch { AppStates.Active => "ok", AppStates.Refused => "danger", _ => "warn" };

    private static void StateBadge(ref Html h, AppRoute r)
    {
        h.Open(Tag.Span); h.Class("badge"u8); h.Class(Tone(r.State));
        TextOr(ref h, "ap.state." + r.State, r.State);
        if (r.State == AppStates.Refused && r.Reason is { } why) { h.Text(" · "); TextOr(ref h, "ap.reason." + why, why); }
        h.Close(Tag.Span);
    }

    /// <summary>The calls of the door as they are written in the audit, and the key of their words (a key cannot hold a slash or a brace).</summary>
    private static string? CallKey(string call) => call switch { "PUT /routes/{host}" => "ap.call.put", "GET /routes/{host}" => "ap.call.get", "GET /routes" => "ap.call.list", "GET /grant" => "ap.call.grant", "GET /proposal/{app}" => "ap.call.proposal", "DELETE /routes/{host}" => "ap.call.delete", _ => null };

    private static void CallCell(ref Html h, AuditRow a)
    {
        if (CallKey(a.Call) is { } key) h.T(key); else h.Text(a.Call);
        if (a.Host is { } host) { h.Text(" · "); h.Open(Tag.Code); h.Text(host); h.Close(Tag.Code); }
    }

    private static void ResultCell(ref Html h, AuditRow a)
    {
        var bad = a.Result.StartsWith("unauthorized", StringComparison.Ordinal) || a.Result.StartsWith("rate_limited", StringComparison.Ordinal) || a.Result.StartsWith("refused", StringComparison.Ordinal);
        h.Open(Tag.Span); h.Class("badge"u8); if (bad) h.Class("danger"u8);
        var colon = a.Result.IndexOf(':');
        var head = colon < 0 ? a.Result : a.Result[..colon];
        TextOr(ref h, "ap.res." + head, head);
        if (colon >= 0) { var tail = a.Result[(colon + 1)..]; h.Text(": "); TextOr(ref h, "ap.reason." + tail, tail); }
        h.Close(Tag.Span);
    }

    public override void Define(PageBody page)
    {
        var g = _app.Grant;
        page.TitleOf(g.Label).SubOf(g.Name).Back("/apps").Layout("stack cx-title");
        page.Action(new LinkButton($"/apps/{g.Id}/key", "ap.new_key", ButtonKind.Tonal) { IconName = Ic.Key });
        page.Action(new LinkButton($"/apps/{g.Id}/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit });
        if (!g.Enabled) page.Add(new Notice("warn", new T("ap.is_off")));
        if (_app.Blocked && g.Waiting > 0) page.Add(new Notice("warn", new T("ap.blocked")));
        page.Add(new Card("ap.may", new AppMay(g)));
        page.Add(new El(Tag.H2, new T("ap.routes")).Class("section-title"));
        page.Add(new Table<AppRoute>(_app.Routes, RouteColumns, "ap.no_routes") { LabelKey = "ap.routes", Empty = new EmptyState(Ic.Globe, "ap.no_routes") });
        if (_app.MoreRoutes) page.Add(new Notice("", new Say("ap.more_routes", ("n", ReadApp.MaxRoutes.ToString()))));
        page.Add(new El(Tag.H2, new T("ap.calls")).Class("section-title"));
        page.Add(new Table<AuditRow>(_app.Audit, CallColumns, "ap.no_calls") { LabelKey = "ap.calls", Empty = new EmptyState(Ic.Inbox, "ap.no_calls") });
    }

    /// <summary>The facts of the grant, in the card of the page.</summary>
    private sealed class AppMay(GrantView g) : IComponent
    {
        public void Write(ref Html h) => AppsPage.May(ref h, g);
    }
}
