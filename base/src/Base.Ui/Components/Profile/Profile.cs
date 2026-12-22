using System.Globalization;
using System.Net;
using System.Text;
using Base.Service;

namespace Base.Ui;

/// <summary>What the profile shows: what runs for the person, what ended and has not been seen, and how many notifications are unread.</summary>
internal sealed record ProfileState(IReadOnlyList<ActivityView> Running, IReadOnlyList<ActivityResult> Unseen, int Unread)
{
    private static readonly IReadOnlyList<ActivityView> NoRun = [];
    private static readonly IReadOnlyList<ActivityResult> NoResult = [];

    public static ProfileState Of(ShellInfo info, Caller caller, int? unread = null) =>
        new(info.Activity is { } list ? list.For(caller.UserId) : NoRun, info.Activity is { } l ? l.Unseen(caller.UserId) : NoResult, unread ?? caller.Unread);

    private bool Failed => Unseen.Any(r => r.Failed);

    /// <summary>The ONE sign at the avatar: a failure, else the ring of what runs, else a finished job, else (a phone only: the PC row has its line) unread notifications, else none.</summary>
    public string Sign(bool phone) => Failed ? "err" : Running.Count > 0 ? "run" : Unseen.Count > 0 ? "done" : phone && Unread > 0 ? "new" : "";
}

/// <summary>
/// The profile (owner, 21 Dec): ONE link to the notifications page, never a menu, a popover or a bell button. On a computer it is the row at the foot of the side list (avatar, name, a small line that is always there: what runs, the result,
/// or how many notifications are new); on a phone it is the avatar in the top bar. At the avatar stands ONE sign: the ring while something runs, otherwise a small round mark with an icon (check, "!", bell). The row never changes its height.
/// <c>b-notify</c> asks <see cref="StateAt"/> when the live channel says something changed and swaps the sign, the line and the count in place; everything it shows is markup the server wrote.
/// </summary>
internal static class Profile
{
    /// <summary>The part that answers with the sign, the line and the count (fetched by Notify.js; <c>?open=1</c> when the person is on the notifications page, where a result is seen at once).</summary>
    public const string StateAt = NotifyHost.ProfileAt;

    private static string Raw(ref Html h, string key, int? n = null) => WebUtility.HtmlDecode(Encoding.UTF8.GetString(n is { } c ? h.Texts.GetPlural(key, c) : h.Texts.Get(key)));

    private static string Fill(string text, params (string Name, string Value)[] values)
    {
        foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return text;
    }

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The line under the name, as plain text, with its tone ("", "ok" or "err"): the result of a job (red before green), what runs, or the number of new notifications.</summary>
    public static string Line(ref Html h, ProfileState s, out string tone)
    {
        tone = "";
        var failed = s.Unseen.Where(r => r.Failed).ToList();
        if (failed.Count > 0)
        {
            tone = "err";
            return failed.Count == 1 ? Fill(Raw(ref h, "profile.failed"), ("label", failed[0].Label)) : Fill(Raw(ref h, "profile.failed_many"), ("n", Num(failed.Count)));
        }
        if (s.Running.Count > 1)
        {
            var mean = ActivityList.Combined(s.Running);
            return mean is { } f ? Fill(Raw(ref h, "profile.run_many_pct"), ("n", Num(s.Running.Count)), ("pct", Num((int)Math.Round(f * 100, MidpointRounding.AwayFromZero)))) : Fill(Raw(ref h, "profile.run_many"), ("n", Num(s.Running.Count)));
        }
        if (s.Running.Count == 1)
        {
            var a = s.Running[0];
            if (a.Done is { } done && a.Total is { } total) return Fill(Raw(ref h, "profile.run_items"), ("label", a.Label), ("done", Num(done)), ("total", Num(total)));
            if (a.Percent is { } p) return Fill(Raw(ref h, "profile.run_pct"), ("label", a.Label), ("pct", Num(p)));
            return Fill(Raw(ref h, "profile.run"), ("label", a.Label));
        }
        if (s.Unseen.Count > 0)
        {
            tone = "ok";
            return s.Unseen.Count == 1 ? Fill(Raw(ref h, "profile.done"), ("label", s.Unseen[0].Label)) : Fill(Raw(ref h, "profile.done_many"), ("n", Num(s.Unseen.Count)));
        }
        return s.Unread <= 0 ? Raw(ref h, "profile.none") : Fill(Raw(ref h, "profile.new", s.Unread), ("n", Num(s.Unread)));
    }

    /// <summary>The sign inside the avatar: the ring, or the small round mark with its icon.</summary>
    public static void Sign(ref Html h, ProfileState s, bool phone)
    {
        var kind = s.Sign(phone);
        if (kind == "") return;
        if (kind == "run") { ActivityRing.Write(ref h, s.Running); return; }
        h.Use("c/ActivityRing.css");
        h.Open(Tag.Span); h.Class("av-sign"u8); h.Class(kind); 
        Icon.Write(ref h, kind == "err" ? Ic.Bang : kind == "done" ? Ic.Check : Ic.Bell, "sg", kind == "new");
        h.Close(Tag.Span);
    }

    private static void Avatar(ref Html h, string name, ProfileState s, bool phone)
    {
        h.Open(Tag.Span); h.Class("avatar"u8); h.Class("act-host"u8); h.Set(Attr.Data("pc"), phone ? "0" : "1"); h.Set(Attr.AriaHidden, "true");
        h.Open(Tag.Span); h.Class("av-l"u8);
        var len = name.Length == 0 ? 0 : StringInfo.GetNextTextElementLength(name);
        h.Text(name.AsSpan(0, len));
        h.Close(Tag.Span);
        Sign(ref h, s, phone);
        h.Close(Tag.Span);
    }

    /// <summary>The row at the foot of the side list (a computer): the link to the notifications page, marked as the current page while it is open.</summary>
    public static void Row(ref Html h, string name, ProfileState s, bool current)
    {
        h.Use("c/Profile.css");
        h.Open(Tag.A); h.Class("nav-item"u8); h.Class("person-row"u8); h.Set(Attr.Href, Bell.Address); h.Set(Attr.Data("profile"), "row"); if (current) h.Set(Attr.AriaCurrent, "page");
        Avatar(ref h, name, s, phone: false);
        h.Open(Tag.Span); h.Class("pr-text"u8);
        h.Open(Tag.Span); h.Class("pr-name"u8); h.Text(name); h.Close(Tag.Span);
        WriteLine(ref h, s);
        h.Close(Tag.Span);
        WriteBell(ref h, s);
        h.Close(Tag.A);
    }

    /// <summary>The avatar in the top bar of a phone: the same link, a round key of its own.</summary>
    public static void PhoneAvatar(ref Html h, string name, ProfileState s, bool current)
    {
        h.Use("c/Profile.css");
        var line = Line(ref h, s, out _);
        h.Open(Tag.A); h.Class("btn"u8); h.Class("icon-only"u8); h.Class("mb-av"u8); h.Set(Attr.Href, Bell.Address); h.Set(Attr.Data("profile"), "avatar"); if (current) h.Set(Attr.AriaCurrent, "page");
        h.Set(Attr.AriaLabel, Raw(ref h, "profile.link") + ": " + line); h.Set(Attr.Title, Raw(ref h, "profile.link"));
        Avatar(ref h, name, s, phone: true);
        h.Close(Tag.A);
    }

    private static void WriteLine(ref Html h, ProfileState s)
    {
        var line = Line(ref h, s, out var tone);
        h.Open(Tag.Span); h.Class("pr-line"u8); if (tone != "") h.Class(tone); h.Text(line); h.Close(Tag.Span);
    }

    private static void WriteBell(ref Html h, ProfileState s)
    {
        h.Open(Tag.Span); h.Class("pr-bell"u8); if (s.Unread > 0) h.Class("has"u8); h.Set(Attr.AriaHidden, "true");
        Icon.Write(ref h, Ic.Bell);
        if (s.Unread > 0) { h.Open(Tag.Span); h.Class("bell-count"u8); if (s.Unread > 99) h.Text("99+"); else h.Number(s.Unread); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }

    /// <summary>The answer of <see cref="StateAt"/>: the sign for each kind of avatar, the line, the bell with its count and the name of the phone's link, each in an element of its own for the script to swap in.</summary>
    public static void State(ref Html h, ProfileState s)
    {
        h.Open(Tag.Div); h.Set(Attr.Data("profile-state"), "");
        foreach (var (name, phone) in new[] { ("sign-pc", false), ("sign-phone", true) })
        {
            h.Open(Tag.Span); h.Set(Attr.Data("for"), name); h.Set(Attr.Data("sign"), s.Sign(phone));
            Sign(ref h, s, phone);
            h.Close(Tag.Span);
        }
        h.Open(Tag.Span); h.Set(Attr.Data("for"), "line"); WriteLine(ref h, s); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Set(Attr.Data("for"), "bell"); WriteBell(ref h, s); h.Close(Tag.Span);
        var line = Line(ref h, s, out _);
        h.Open(Tag.Span); h.Set(Attr.Data("for"), "label"); h.Set(Attr.Data("label"), Raw(ref h, "profile.link") + ": " + line); h.Close(Tag.Span);
        h.Close(Tag.Div);
    }
}

/// <summary>The answer of <see cref="Profile.StateAt"/> as a component (the part of the base writes it): the sign, the line and the count of one person, from what the app runs and the number of unread notifications.</summary>
public sealed class ProfileSnapshot(ShellInfo info, Caller caller, int unread) : IComponent
{
    public void Write(ref Html h) => Profile.State(ref h, ProfileState.Of(info, caller, unread));
}

/// <summary>
/// The profile as one of its two shapes from a given state, for the catalogue and for tests (the shell writes it from the caller and what the app runs): the row of a computer (<c>Phone</c> false) or the avatar of a phone's top bar.
/// <paramref name="running"/> are the jobs running now, <paramref name="unseen"/> the results not seen yet, <paramref name="unread"/> the new notifications.
/// </summary>
public sealed class ProfileView(string name, IReadOnlyList<ActivityView> running, IReadOnlyList<ActivityResult> unseen, int unread) : IComponent
{
    /// <summary>The avatar of the phone's top bar instead of the row of a computer.</summary>
    public bool Phone { get; init; }

    /// <summary>The page of the notifications is open: the row is marked as the current page.</summary>
    public bool Current { get; init; }

    public void Write(ref Html h)
    {
        var state = new ProfileState(running, unseen, unread);
        if (Phone) Profile.PhoneAvatar(ref h, name, state, Current); else Profile.Row(ref h, name, state, Current);
    }
}
