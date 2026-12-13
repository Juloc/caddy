using System.Text;
using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>One change in plain words (a code of the server and its subject), in the language of the request: "Route app.example.com added". The fields of a change are named with their own texts.</summary>
internal static class ChangeWords
{
    public static void Write(ref Html h, Change c)
    {
        var names = new System.Collections.Generic.List<string>(c.Fields.Count);
        foreach (var f in c.Fields) names.Add(Label(ref h, f));
        var fields = string.Join(", ", names);
        var key = "change." + c.Code;
        if (!h.Texts.Has(key)) { h.Text(c.Code); h.Text(" "); h.Text(c.Subject); return; }
        h.T(key, ("subject", c.Subject), ("fields", fields));
    }

    private static string Label(ref Html h, string field)
    {
        // the texts are snake_case, the fields of a change camelCase ("upstreamHost" is the text "label.upstream_host")
        var key = "label." + string.Concat(field.Select(ch => char.IsUpper(ch) ? "_" + char.ToLowerInvariant(ch) : ch.ToString()));
        return h.Texts.TryGet(key, out var text) ? Encoding.UTF8.GetString(text) : field;
    }

    /// <summary>
    /// The list of changes, one line each with its mark; an empty list says that nothing changes. At most <paramref name="max"/> lines are written and the rest is a count: an import of a thousand routes must not make a page of a thousand lines
    /// (the page budget of 100 kB, PERF-01); the technical change and the history hold the rest.
    /// </summary>
    public sealed class Lines(IReadOnlyList<Change> changes, string emptyKey, int max = 50) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/ApplyPage.css");
            if (changes.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T(emptyKey); h.Close(Tag.P); return; }
            h.Open(Tag.Ul); h.Class("changes"u8);
            var shown = 0;
            foreach (var c in changes)
            {
                if (shown++ == max) break;
                h.Open(Tag.Li); Icon.Write(ref h, Ic.Check);
                h.Open(Tag.Span); ChangeWords.Write(ref h, c);
                if (c.Before is not null || c.After is not null)
                {
                    h.Text(" "); h.Open(Tag.Span); h.Class("ba"u8); h.Class("mono"u8);
                    if (c.Before is not null) h.Text(c.Before);
                    if (c.Before is not null && c.After is not null) h.Text(" → ");
                    if (c.After is not null) h.Text(c.After);
                    h.Close(Tag.Span);
                }
                h.Close(Tag.Span);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
            if (changes.Count > max) { h.Open(Tag.P); h.Class("muted"u8); h.Plural("apply.more_changes", changes.Count - max); h.Close(Tag.P); }
        }
    }

    /// <summary>The changes as counts ("5 domains added, 21 routes added, 3 providers added"): one phrase per kind of change, in the order they first occur; the full list is in a fold below.</summary>
    public sealed class Counts(IReadOnlyList<Change> changes, string emptyKey) : IComponent
    {
        public void Write(ref Html h)
        {
            if (changes.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T(emptyKey); h.Close(Tag.P); return; }
            var order = new System.Collections.Generic.List<string>();
            var count = new System.Collections.Generic.Dictionary<string, int>();
            foreach (var c in changes)
            {
                if (!h.Texts.Has("change.sum." + c.Code + ".other")) { count["?"] = count.GetValueOrDefault("?") + 1; if (!order.Contains("?")) order.Add("?"); continue; }
                count[c.Code] = count.GetValueOrDefault(c.Code) + 1;
                if (!order.Contains(c.Code)) order.Add(c.Code);
            }
            h.Open(Tag.P);
            for (var i = 0; i < order.Count; i++)
            {
                if (i > 0) h.Text(", ");
                if (order[i] == "?") h.Plural("apply.sum.other", count["?"]); else h.Plural("change.sum." + order[i], count[order[i]]);
            }
            h.Close(Tag.P);
        }
    }

    /// <summary>The warnings of a plan: a new certificate is ordered (one note for all of them), the rest one line each.</summary>
    public sealed class Warnings(IReadOnlyList<Warning> warnings, bool anyChange) : IComponent
    {
        public void Write(ref Html h)
        {
            var certs = new System.Collections.Generic.List<string>();
            foreach (var w in warnings) if (w.Code == "cert.new") certs.Add(w.Subject);
            if (certs.Count > 0) new Notice("warn", new Say("warning.cert.new", ("subject", string.Join(", ", certs.Take(10)) + (certs.Count > 10 ? " …" : "")))).Write(ref h);
            else if (anyChange) new Notice("ok", new T("apply.cert_covered")).Write(ref h);
            var others = false;
            foreach (var w in warnings) if (w.Code != "cert.new") others = true;
            if (!others) return;
            h.Open(Tag.Ul); h.Class("changes"u8);
            var written = 0;
            foreach (var w in warnings)
            {
                if (w.Code == "cert.new") continue;
                if (written++ == 20) break;
                h.Open(Tag.Li); Icon.Write(ref h, Ic.Alert);
                h.Open(Tag.Span);
                var key = "warning." + w.Code;
                if (h.Texts.Has(key)) h.T(key, "subject", w.Subject); else { h.Text(w.Code); h.Text(" "); h.Text(w.Subject); }
                h.Close(Tag.Span); h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
    }
}

/// <summary>The three steps a person knows of the engine's eight (0.x shows them so): check, apply, verify. A step that was not reached stands "queued"; one that runs now "run"; the rollback, when there was one, stands after them.</summary>
internal static class ApplyStepsView
{
    private static readonly (string Key, string[] Names)[] Groups = [("check", ["lock", "read_live", "build", "secrets", "record"]), ("apply", ["load"]), ("verify", ["verify", "seal"])];

    public readonly record struct Shown(string Key, string State);

    /// <summary>The state of each of the three steps from what is recorded, and the rollback when there was one. The steps of an apply are written when it ends, so a revision that is still applying has none: it has passed its checks (it exists) and its load runs.</summary>
    public static IReadOnlyList<Shown> Of(Revision revision, IReadOnlyList<RevisionStep> steps)
    {
        var shown = new System.Collections.Generic.List<Shown>(4);
        if (revision.State == "applying" && steps.Count == 0)
            return [new("check", "ok"), new("apply", "run"), new("verify", "queued")];
        if (steps.Count == 0 && revision.State != "applied") return [];     // nothing was recorded (a start that was interrupted): no step is claimed
        var finished = revision.State != "applying";
        foreach (var (key, names) in Groups)
        {
            var mine = steps.Where(s => names.Contains(s.Name)).ToList();
            // a step that failed says so; one after it was not reached (a finished apply) or waits (one that runs); an applied revision passed them all
            shown.Add(new(key, mine.Any(s => s.State == "failed") ? "failed" : mine.Count > 0 || revision.State == "applied" ? "ok" : finished ? "skipped" : "queued"));
        }
        if (steps.FirstOrDefault(s => s.Name == "rollback") is { } rollback) shown.Add(new("rollback", rollback.State == "ok" ? "ok" : "failed"));
        return shown;
    }

    public sealed class Steps(IReadOnlyList<Shown> shown) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/ApplyPage.css");
            h.Open(Tag.Ol); h.Class("ap-steps"u8); h.AttrT(Attr.AriaLabel, "apply.steps");
            foreach (var s in shown)
            {
                h.Open(Tag.Li); h.Class("ap-step"u8); h.Class(s.State);
                h.Open(Tag.Span); h.Class("ap-mark"u8);
                Icon.Write(ref h, s.State switch { "ok" => Ic.CheckCircle, "failed" => Ic.XCircle, "run" => Ic.Refresh, "skipped" => "minus", _ => "circle" });
                h.Close(Tag.Span);
                h.Open(Tag.Span); h.T("apply.step." + s.Key); h.Close(Tag.Span);
                // what went wrong or was left out is said in words; the rest has its mark (a screen reader gets all of them)
                h.Open(Tag.Span); if (s.State is "ok" or "queued" or "run") h.Class("sr-only"u8); else h.Class("ap-step-note"u8); h.T("apply.state." + s.State); h.Close(Tag.Span);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ol);
        }
    }
}
