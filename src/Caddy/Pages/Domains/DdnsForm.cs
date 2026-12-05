using Base.Core;
using Base.Ui;
using Caddy.Dns;

namespace Caddy.Pages;

/// <summary>
/// The dialog of a DDNS job, shared by the page of a new job and the page of an existing one: in two columns, the job on the left (type, name, how often, "take over an existing record") and on the right what its first run would do. 0.x asked the provider while
/// the person typed; a page has no live look, so the first press of the main button is the question ("Look at the first run": the same dialog again with the answer) and the second one makes or saves the job.
/// </summary>
internal static class DdnsForm
{
    public const string FormId = "dialog-form";
    public static readonly string[] Everys = ["60", "300", "900", "3600"];

    public static string EveryOf(int seconds) => Everys.Contains(seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)) ? seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) : "300";

    /// <param name="existing">The job's name and type, shown and not changed (a job keeps one name).</param>
    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, (string FullName, string Type)? existing, string type, string name, string every, bool keep, DdnsRunner.FirstLook? look,
        string mainKey, string mainDo, IReadOnlyList<IComponent> start, IComponent? notice, string? domainName)
    {
        List<IComponent> left = [];
        if (existing is { } held)
        {
            left.Add(new El(Tag.Dl,
                new El(Tag.Dt, new T("dn.name")), new El(Tag.Dd, new El(Tag.Span, new Text(held.FullName)).Class("mono")),
                new El(Tag.Dt, new T("dn.col.type")), new El(Tag.Dd, new Text(held.Type))).Class("facts"));
        }
        else
        {
            left.Add(new ChoiceTiles("recordType", "dn.col.type", state, [new Tile("A", "dd.type.a", "dd.ipv4"), new Tile("AAAA", "dd.type.aaaa", "dd.ipv6")], type));
            left.Add(new FormControl("name", "dn.name", state, maxLength: 200, start: name).Required().Placeholder("dd.name.ph").Hints("off").Raw());
        }
        left.Add(new FormSegmented("every", "dd.every", state, [new("60", "dd.every.1"), new("300", "dd.every.5"), new("900", "dd.every.15"), new("3600", "dd.every.60")], every));
        left.Add(new FormSwitch("keepOnMyAddress", "dd.keep", state, keep, "dd.keep.hint"));
        List<IComponent> right = [new El(Tag.H3, new T("dd.first")).Class("section-title")];
        if (look is not null)
            right.Add(new Notice(look.Action is "create" or "keep" or "change" ? "info" : "warn", new Say("ddns.first." + look.Action, ("address", look.Address ?? ""), ("existing", look.Existing ?? ""))));
        else right.Add(new El(Tag.P, new T(existing is null ? "dd.first.ask" : "dd.first.edit")).Class("muted"));
        if (look?.Detail is { } detail) right.Add(new El(Tag.P, new Text(detail)).Class("muted"));
        right.Add(new El(Tag.P, new T("ddns.hint")).Class("muted"));
        List<IComponent> body = [];
        if (notice is not null) body.Add(notice);
        body.Add(new DialogCols([.. left], [.. right]));
        return new DialogCard(titleKey, closeHref, [new Form(action, [.. body]) { Id = FormId }], [.. start],
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(mainKey, ButtonKind.Primary) { IconName = mainKey == "dd.look" ? Ic.Eye : Ic.Check, FormId = FormId, Name = "do", Value = mainDo }], 'l');
    }
}
