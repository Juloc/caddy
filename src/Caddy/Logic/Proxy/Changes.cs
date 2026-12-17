using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Caddy.Proxy;

/// <summary>One change in plain words: a stable code (the browser turns it into a sentence in the person's language), what it is about, and which fields changed.</summary>
public sealed record Change(string Code, string Subject, IReadOnlyList<string> Fields, Guid? Id = null, string? Before = null, string? After = null);

public sealed record Warning(string Code, string Subject);

[JsonConverter(typeof(CamelEnumConverter<DiffOp>))]
public enum DiffOp { Same, Added, Removed }
public sealed record DiffLine(DiffOp Op, string Text);

/// <summary>The change list (derived from the data, not from the JSON), the warnings and the line diff of two documents (ARCHITECTURE.md, section 2, "Draft, preview, apply").</summary>
public static class Changes
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<Change> Compute(Snapshot? before, Snapshot after)
    {
        before ??= new Snapshot([], [], []);
        var list = new List<Change>();
        var oldDomains = before.Domains.ToDictionary(d => d.Id);
        var newDomains = after.Domains.ToDictionary(d => d.Id);

        foreach (var d in after.Domains)
            if (!oldDomains.TryGetValue(d.Id, out var o)) list.Add(new("domain.added", d.Name, [], d.Id));
            else if (Differing(o with { ExtraWildcards = o.Extra }, d with { ExtraWildcards = d.Extra }) is { Count: > 0 } f) list.Add(new("domain.changed", d.Name, f, d.Id));
        foreach (var d in before.Domains.Where(d => !newDomains.ContainsKey(d.Id))) list.Add(new("domain.removed", d.Name, [], d.Id));

        string Label(RouteData r, Dictionary<Guid, DomainData> domains) =>
            (domains.TryGetValue(r.DomainId, out var d) ? ProxyValidator.HostOf(d, r) : "?") + (r.PathPrefix == "/" ? "" : r.PathPrefix);

        var oldRoutes = before.Routes.ToDictionary(r => r.Id);
        var newRoutes = after.Routes.ToDictionary(r => r.Id);
        foreach (var r in after.Routes)
            if (!oldRoutes.TryGetValue(r.Id, out var o)) { if (r.Enabled) list.Add(new("route.added", Label(r, newDomains), [], r.Id, After: Target(r))); }
            else if (!o.Equals(r) && NoMarks(Differing(o, r)) is { Count: > 0 } f)   // equal records (the usual route) need no serialising to be told equal; the wait page mark is no change of the route (section 15)
            {
                if (o.Enabled && !r.Enabled) list.Add(new("route.disabled", Label(o, oldDomains), [], r.Id, Target(o)));
                else if (!o.Enabled && r.Enabled) list.Add(new("route.enabled", Label(r, newDomains), [], r.Id, After: Target(r)));
                else if (r.Enabled) list.Add(new("route.changed", Label(r, newDomains), f.Where(x => x != "enabled").ToArray(), r.Id, Target(o) is var tb && Target(r) is var ta && tb != ta ? tb : null, Target(o) != Target(r) ? Target(r) : null));
            }
        foreach (var r in before.Routes.Where(r => r.Enabled && !newRoutes.ContainsKey(r.Id))) list.Add(new("route.removed", Label(r, oldDomains), [], r.Id, Target(r)));

        var oldProviders = before.Providers.ToDictionary(p => p.Id);
        foreach (var p in after.Providers)
            if (!oldProviders.TryGetValue(p.Id, out var o)) list.Add(new("provider.added", p.Label, [], p.Id));
            else if (Differing(o, p) is { Count: > 0 } f) list.Add(new("provider.changed", p.Label, f, p.Id));
        foreach (var p in before.Providers.Where(p => after.Providers.All(n => n.Id != p.Id))) list.Add(new("provider.removed", p.Label, [], p.Id));
        return list;
    }

    public static IReadOnlyList<Warning> Warnings(Snapshot? before, Snapshot after)
    {
        var old = before is null ? [] : ConfigBuilder.ManagedNames(before);
        var list = ConfigBuilder.ManagedNames(after).Except(old).Order(StringComparer.Ordinal).Select(n => new Warning("cert.new", n)).ToList();
        // a custom route is free text: it is checked, but what it does inside its own route is the administrator's to judge
        var domains = after.Domains.ToDictionary(d => d.Id);
        var oldRoutes = (before?.Routes ?? []).ToDictionary(r => r.Id);
        foreach (var r in after.Routes.Where(r => r.Enabled && r.Kind == RouteKinds.Custom && domains.TryGetValue(r.DomainId, out var d) && d.Enabled))
            if (!oldRoutes.TryGetValue(r.Id, out var o) || o.CustomText != r.CustomText || !o.Enabled) list.Add(new("route.custom", ProxyValidator.HostOf(domains[r.DomainId], r)));
        // a path that a POST may reach from abroad, new or changed: the country rule skips it (the block list does not)
        foreach (var r in after.Routes.Where(r => r.Enabled && r.AbroadPath is { Length: > 0 } && !r.HomeOnly && domains.TryGetValue(r.DomainId, out var d) && d.Enabled))
            if (!oldRoutes.TryGetValue(r.Id, out var o) || o.AbroadPath != r.AbroadPath || !o.Enabled) list.Add(new("route.abroad", ProxyValidator.HostOf(domains[r.DomainId], r) + r.AbroadPath));
        // a whole host the country rule skips, newly or again (the block list still applies)
        foreach (var r in after.Routes.Where(r => r.Enabled && r.World && !r.HomeOnly && domains.TryGetValue(r.DomainId, out var d) && d.Enabled))
            if (!oldRoutes.TryGetValue(r.Id, out var o) || !o.World || !o.Enabled) list.Add(new("route.world", ProxyValidator.HostOf(domains[r.DomainId], r)));
        // one host with protected and unprotected routes: protection by path prefix is only as strong as the upstream's reading of paths
        foreach (var g in after.Routes.Where(r => r.Enabled && domains.TryGetValue(r.DomainId, out var d) && d.Enabled).GroupBy(r => ProxyValidator.HostOf(domains[r.DomainId], r)))
            if (g.Any(r => r.Protected) && g.Any(r => !r.Protected)) list.Add(new("host.mixed", g.Key));
        return list;
    }

    /// <summary>What a route does, as one plain text that needs no language ("upstream:9000", "301 https://example.net"): the before and after of a change in the history.</summary>
    internal static string Target(RouteData r) => r.Kind switch
    {
        RouteKinds.Proxy => $"{r.UpstreamHost}:{r.UpstreamPort}",
        RouteKinds.Redirect => $"{(r.RedirectPermanent ? 301 : 302)} {r.RedirectTarget}",
        RouteKinds.Answer => $"{r.AnswerStatus}",
        _ => "custom",
    };

    private static List<string> NoMarks(List<string> fields) => [.. fields.Where(x => x is not ("maintenance" or "maintenanceDetails"))];

    private static List<string> Differing<T>(T a, T b)
    {
        var x = JsonSerializer.SerializeToNode(a, Json)!.AsObject();
        var y = JsonSerializer.SerializeToNode(b, Json)!.AsObject();
        return [.. y.Select(p => p.Key).Where(k => x[k]?.ToJsonString() != y[k]?.ToJsonString())];
    }

    /// <summary>A line diff with the common start and end cut off first; very large differences are summarised.</summary>
    public static IReadOnlyList<DiffLine> LineDiff(string before, string after, int context = 3, int maxCells = 4_000_000)
    {
        var a = before.Split('\n'); var b = after.Split('\n');
        int start = 0; while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        int ea = a.Length, eb = b.Length; while (ea > start && eb > start && a[ea - 1] == b[eb - 1]) { ea--; eb--; }
        var result = new List<DiffLine>();
        foreach (var line in a.Skip(Math.Max(0, start - context)).Take(Math.Min(context, start))) result.Add(new(DiffOp.Same, line));
        int n = ea - start, m = eb - start;
        if ((long)n * m > maxCells)
        {
            result.AddRange(a.Skip(start).Take(n).Select(l => new DiffLine(DiffOp.Removed, l)));
            result.AddRange(b.Skip(start).Take(m).Select(l => new DiffLine(DiffOp.Added, l)));
        }
        else
        {
            var lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            int p = 0, q = 0;
            while (p < n && q < m)
            {
                if (a[start + p] == b[start + q]) { result.Add(new(DiffOp.Same, a[start + p])); p++; q++; }
                else if (lcs[p + 1, q] >= lcs[p, q + 1]) result.Add(new(DiffOp.Removed, a[start + p++]));
                else result.Add(new(DiffOp.Added, b[start + q++]));
            }
            while (p < n) result.Add(new(DiffOp.Removed, a[start + p++]));
            while (q < m) result.Add(new(DiffOp.Added, b[start + q++]));
        }
        foreach (var line in a.Skip(ea).Take(context)) result.Add(new(DiffOp.Same, line));
        return result;
    }

    /// <summary>The canonical document, written with line breaks, for the diff (the order of keys is already fixed).</summary>
    public static string Pretty(string canonical)
    {
        var node = JsonNode.Parse(canonical)!;
        Collapse(node);
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>
    /// The long lists of networks (block lists, countries: thousands of lines, section 12 of the architecture) are one line in a diff: how many and a digest of them, so a change of one
    /// network still shows and the preview stays small.
    /// </summary>
    private static void Collapse(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                {
                    if (key == "ranges" && o[key] is JsonArray { Count: > 12 } ranges && ranges.All(x => x is JsonValue v && v.TryGetValue<string>(out _)))
                    {
                        var list = ranges.Select(x => x!.GetValue<string>()).ToList();
                        o[key] = new JsonArray($"{list.Count} networks, {Caddy.Shield.Nets.Digest(list)}");
                    }
                    else Collapse(o[key]);
                }
                break;
            case JsonArray a: foreach (var x in a) Collapse(x); break;
        }
    }
}
