using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;

namespace Base.Web.Pages;

/// <summary>The few parts the base's own pages share. Each is written in the look of the 0.x cards and lists (<c>ui/account.js</c>, <c>ui/people.js</c>), with the same classes, so the family keeps one look.</summary>
internal static class Words
{
    /// <summary>The name of a role in the language of the page: the app's own words, else the key itself.</summary>
    public static string Role(AppRoles roles, string? key, string language) =>
        roles.All.FirstOrDefault(r => r.Key == key) is { } r ? r.Name.For(language) : key ?? "";
}

/// <summary>The words for an error that belongs to no field, as a notice at the top of a form or a dialog; nothing when the form has no such problem.</summary>
internal sealed class ProblemNotice(Error? problem) : IComponent
{
    public void Write(ref Html h)
    {
        if (problem is null) return;
        new Notice("danger", new ProblemText(problem)).Write(ref h);
    }
}

/// <summary>The round mark at the start of a row: an icon (<c>row-lead</c>).</summary>
internal sealed class Lead(string icon) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("row-lead"u8); Icon.Write(ref h, icon); h.Close(Tag.Span);
    }
}

/// <summary>One row of a list in a card (<c>row</c>, with a round lead (a <see cref="Lead"/> or an <see cref="Initial"/>), a title, a second line and what stands at the end), as the 0.x lists drew it.</summary>
internal sealed class ListRow(IComponent lead, IComponent title, IComponent? sub, params IComponent[] end) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Li);
        h.Open(Tag.Div); h.Class("row"u8); h.Class("wrap"u8);
        lead.Write(ref h);
        h.Open(Tag.Div); h.Class("row-main"u8);
        h.Open(Tag.Span); h.Class("row-title"u8); title.Write(ref h); h.Close(Tag.Span);
        if (sub is not null) { h.Open(Tag.Span); h.Class("row-sub"u8); sub.Write(ref h); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        foreach (var e in end) e.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Li);
    }
}

/// <summary>A list in a card without padding: its rows are lines.</summary>
internal sealed class RowList(params IComponent[] rows) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("list"u8);
        foreach (var r in rows) r.Write(ref h);
        h.Close(Tag.Ul);
    }
}

/// <summary>A card with a title and one action at the right of the title, the list or table below it (<c>flushCard()</c> of 0.x).</summary>
internal sealed class HeadedCard(string titleKey, IComponent? action, params IComponent[] body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("flush"u8);
        h.Open(Tag.Div); h.Class("card-head"u8);
        h.Open(Tag.H2); h.Class("card-title"u8); h.T(titleKey); h.Close(Tag.H2);
        action?.Write(ref h);
        h.Close(Tag.Div);
        foreach (var b in body) b.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>A person's initial in a round mark (<c>avatar</c>).</summary>
internal sealed class Initial(string name) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("avatar"u8);
        var len = name.Length == 0 ? 0 : System.Globalization.StringInfo.GetNextTextElementLength(name);
        h.Text(name.AsSpan(0, len));
        h.Close(Tag.Span);
    }
}

/// <summary>A role of the app, in the words of the page's language.</summary>
internal sealed class RoleName(AppRoles roles, string? key) : IComponent
{
    public void Write(ref Html h)
    {
        if (key is null) { h.T("role.none"); return; }
        h.Text(Words.Role(roles, key, h.Texts.Language));
    }
}

/// <summary>The choice of a role: a select whose options are the app's roles, named in the language of the page.</summary>
internal sealed class RoleSelect(string name, FormState state, IReadOnlyList<AppRole> roles, string start) : IComponent
{
    public void Write(ref Html h)
    {
        var language = h.Texts.Language;
        new FormSelect(name, "people.role", state, [.. roles.Select(r => new Choice(r.Key, "", Text: r.Name.For(language)))], start).Write(ref h);
    }
}

/// <summary>What a browser calls itself, in a few words a person recognises ("Firefox on Linux"), and the icon that fits (<c>deviceName()</c> of 0.x).</summary>
internal static class DeviceName
{
    public static (string Browser, string Os, string Icon) Of(string? userAgent)
    {
        var ua = userAgent ?? "";
        var os = ua.Contains("Android", StringComparison.Ordinal) ? "Android"
            : ua.Contains("iPhone", StringComparison.Ordinal) || ua.Contains("iPad", StringComparison.Ordinal) || ua.Contains("iPod", StringComparison.Ordinal) ? "iOS"
            : ua.Contains("Windows", StringComparison.Ordinal) ? "Windows"
            : ua.Contains("Mac OS X", StringComparison.Ordinal) || ua.Contains("Macintosh", StringComparison.Ordinal) ? "macOS"
            : ua.Contains("Linux", StringComparison.Ordinal) || ua.Contains("X11", StringComparison.Ordinal) ? "Linux" : "";
        var browser = ua.Contains("Firefox/", StringComparison.Ordinal) ? "Firefox"
            : ua.Contains("Edg/", StringComparison.Ordinal) ? "Edge"
            : ua.Contains("OPR/", StringComparison.Ordinal) ? "Opera"
            : ua.Contains("Chrome/", StringComparison.Ordinal) ? "Chrome"
            : ua.Contains("Safari/", StringComparison.Ordinal) ? "Safari" : "";
        var phone = ua.Contains("Android", StringComparison.Ordinal) || ua.Contains("iPhone", StringComparison.Ordinal) || ua.Contains("iPod", StringComparison.Ordinal) || ua.Contains("Mobile", StringComparison.Ordinal);
        return (browser, os, phone ? Ic.Phone : os.Length > 0 ? Ic.Laptop : Ic.Monitor);
    }
}

/// <summary>The name of a device in the words of the page: "Firefox on Linux", the browser or the system alone, or "Unknown device".</summary>
internal sealed class DeviceLabel(string? userAgent) : IComponent
{
    public void Write(ref Html h)
    {
        var (browser, os, _) = DeviceName.Of(userAgent);
        if (browser.Length > 0 && os.Length > 0) h.T("devices.on", ("browser", browser), ("os", os));
        else if (browser.Length > 0 || os.Length > 0) h.Text(browser.Length > 0 ? browser : os);
        else h.T("devices.unknown");
    }
}

/// <summary>
/// The question before a step that cannot be undone, as a small dialog page (DIALOG-01), like <see cref="Confirm"/> but with a question made of components (a device's name is a text of the page's language, a person's name is data).
/// The button names the action; "Cancel" leads back; the button posts to <paramref name="action"/>.
/// </summary>
internal sealed class ConfirmDialog(string titleKey, IComponent[] question, string confirmKey, string action, string cancelHref, bool danger = true, string icon = Ic.Trash, Error? problem = null) : IComponent
{
    public void Write(ref Html h)
    {
        const string id = "confirm-form";
        // what the logic refused (the last administrator, a person who acts on themselves) stands at the top, in words
        var body = new IComponent[question.Length + 2];
        body[0] = new ProblemNotice(problem);
        for (var i = 0; i < question.Length; i++) body[i + 1] = question[i];
        body[^1] = new Form(action) { Id = id, Layout = "" };
        new DialogCard(titleKey, cancelHref, body, [],
            [new LinkButton(cancelHref, "common.cancel", ButtonKind.Quiet), new Button(confirmKey, danger ? ButtonKind.Danger : ButtonKind.Primary) { FormId = id, IconName = icon }],
            size: 's').Write(ref h);
    }
}

/// <summary>A line of quiet text in a dialog, by key.</summary>
internal sealed class Muted(IComponent content) : IComponent
{
    public Muted(string key) : this(new T(key)) { }

    public void Write(ref Html h)
    {
        h.Open(Tag.P); h.Class("muted"u8); content.Write(ref h); h.Close(Tag.P);
    }
}
