using System.Globalization;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The waiting changes of the apply window, one folding line for each: a tag with a sign and a word (new, changed, off, on, removed), the address, in plain words what changes and who made it; open, the facts before and after. An address that everybody would
/// reach afterwards says so in red. The key of a line drops that one change.
/// </summary>
internal sealed class PendingList(IReadOnlyList<PendingRow> rows, bool canDrop, string action) : IComponent
{
    /// <summary>At most this many lines, the rest is a count (a window of an import must stay a window).</summary>
    private const int Max = 30;

    public void Write(ref Html h)
    {
        if (rows.Count == 0) { new Muted("apply.none.text").Write(ref h); return; }
        foreach (var row in rows.Take(Max))
        {
            var r = row;
            List<IComponent> keys = [];
            if (canDrop && r.CanDrop && r.Change.Id is { } id)
                keys.Add(new PostButton(action, "apply.drop") { Mini = true, PhoneRound = true, IconName = Ic.X, Fields = [("do", "drop"), ("id", id.ToString("D"))] });
            var (line, red) = Words(ref h, r);
            new FoldCard("apply.changes", new Details(r))
            {
                TitleText = r.Change.Subject.Replace("/", "\u200B/", StringComparison.Ordinal),     // a long address breaks before its path, not in a word and not under the key
                SubText = line,
                Lead = new El(Tag.Span, new Kind(r.Kind)).Class("rt-below").Class("rt-kind"),     // the tag stays whole beside a long name, and the names stand under one another
                Values = red is null ? null : new Markup((ref Html w) => Badge.Text(ref w, red, "danger", "unlock")),
                Actions = [.. keys],
            }.Write(ref h);
        }
        if (rows.Count > Max) new Muted(new Markup((ref Html w) => w.Plural("apply.more_changes", rows.Count - Max))).Write(ref h);
    }

    private static string AccessKey(Reach reach) => reach switch { Reach.SignIn => "rt.zugang.login", Reach.SignInHome => "rt.zugang.login_home", Reach.Home => "rt.zugang.home", Reach.Open => "rt.zugang.open", _ => "apply.reach.none" };

    private sealed class Kind(string kind) : IComponent
    {
        public void Write(ref Html h)
        {
            var (state, icon) = kind switch { "new" => ("ok", Ic.Plus), "removed" => ("blocked", Ic.Trash), "off" => ("hidden", "power"), "on" => ("ok", "play"), _ => ("warn", Ic.Edit) };
            StateTag.Write(ref h, state, "apply.kind." + kind, icon: icon);
        }
    }

    private static string Fields(ref Html h, PendingRow r)
    {
        // what the line says in its own words is not named again as a field
        var names = new List<string>();
        foreach (var f in r.Change.Fields)
            if (f is not ("upstreamHost" or "upstreamPort" or "protected" or "homeOnly" or "enabled" or "redirectTarget" or "answerStatus"))
                names.Add(ChangeWords.Label(ref h, f));
        return string.Join(", ", names);
    }

    /// <summary>The line under the address in plain words (what changes, who reaches it, who made it) and, apart, the words for an address that opens to everybody (they stand in red).</summary>
    private static (string Line, string? Red) Words(ref Html h, PendingRow r)
    {
        var parts = new List<string>(4);
        string? red = null;
        // who reaches it afterwards, and before when that was another one
        var access = r.Before is Reach.None || r.Before == r.After ? h.Plain(AccessKey(r.After)) : h.Plain(AccessKey(r.Before)) + " → " + h.Plain(AccessKey(r.After));
        var says = false;
        switch (r.Change.Code.StartsWith("route.", StringComparison.Ordinal) ? r.Kind : "")
        {
            case "new": parts.Add(h.Plain("apply.row.new").Replace("{target}", r.TargetAfter ?? "", StringComparison.Ordinal)); says = true; break;
            case "removed": parts.Add(h.Plain("apply.row.removed").Replace("{target}", r.TargetBefore ?? "", StringComparison.Ordinal)); says = r.Opens; break;
            case "off": parts.Add(h.Plain("apply.row.off")); says = r.Opens; break;
            case "on": parts.Add(h.Plain("apply.row.on")); says = true; break;
            case "changed":
                if (r.TargetBefore != r.TargetAfter) parts.Add(h.Plain("apply.row.target").Replace("{before}", r.TargetBefore ?? "", StringComparison.Ordinal).Replace("{after}", r.TargetAfter ?? "", StringComparison.Ordinal));
                says = r.Before != r.After;
                if (Fields(ref h, r) is { Length: > 0 } other) parts.Add(h.Plain("apply.row.fields").Replace("{fields}", other, StringComparison.Ordinal));
                if (parts.Count == 0 && !says) parts.Add(h.Plain("apply.row.other"));
                break;
            default: parts.Add(h.Plain("apply.row.other")); break;
        }
        // the line's own address open to all says it in its access words; another address it opens (the old one of a moved route) is named
        var own = r.Opens && r.After == Reach.Open && string.Equals(r.Opened, r.Address, StringComparison.OrdinalIgnoreCase);
        if (says) { if (own) red = access; else parts.Add(access); }
        if (r.Opens && red is null)
        {
            // the address stands in the line under the name, which wraps; the badge beside the name stays short
            parts.Add(h.Plain("apply.row.opens").Replace("{address}", r.Opened, StringComparison.Ordinal));
            red = h.Plain("apply.row.opens_badge");
        }
        if (By(ref h, r) is { Length: > 0 } by) parts.Add(by);
        return (string.Join(" · ", parts), red);
    }

    private static string By(ref Html h, PendingRow r)
    {
        var names = new List<string>(r.By.Count);
        foreach (var a in r.By) names.Add(a.Tool ? h.Plain("apply.by.tool").Replace("{name}", a.Name, StringComparison.Ordinal) : a.Name);
        var who = string.Join(", ", names);
        if (who.Length == 0 && r.App is { } app) who = app;
        return who.Length == 0 ? "" : h.Plain("apply.by").Replace("{who}", who, StringComparison.Ordinal);
    }

    private sealed class Details(PendingRow r) : IComponent
    {
        public void Write(ref Html h)
        {
            var facts = new List<(string, IComponent)>();
            if (r.Change.Code.StartsWith("route.", StringComparison.Ordinal))
            {
                if (r.TargetBefore is { } before) facts.Add(("apply.fact.target_before", new MonoText(before)));
                if (r.TargetAfter is { } after && after != r.TargetBefore) facts.Add(("apply.fact.target_after", new MonoText(after)));
                if (r.Before != Reach.None) facts.Add(("apply.fact.access_before", new T(AccessKey(r.Before))));
                facts.Add(("apply.fact.access_after", new T(AccessKey(r.After))));
            }
            if (r.Change.Fields.Count > 0)
            {
                var names = new List<string>(r.Change.Fields.Count);
                foreach (var f in r.Change.Fields) names.Add(ChangeWords.Label(ref h, f));
                facts.Add(("apply.fact.fields", new Text(string.Join(", ", names))));
            }
            var by = By(ref h, r);
            facts.Add(("apply.fact.by", new Text(by.Length > 0 ? by : h.Plain("apply.by.unknown"))));
            new Base.Ui.Facts([.. facts]).Write(ref h);
        }
    }
}
