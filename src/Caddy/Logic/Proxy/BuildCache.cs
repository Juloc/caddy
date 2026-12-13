using Base.Core;
using System.Text.Json;

namespace Caddy.Proxy;

/// <summary>
/// The apply pages build the document of the same data and settings again and again (the plan, the live part, the expected digest: each a pass over every route; PERF-01). This keeps the last few results by a
/// digest of the input (data and settings as the revisions store them), so the same input is built once. A result is a pure function of its input, so a hit gives the very same text; a build that fails is not kept.
/// In memory only.
/// </summary>
public static class BuildCache
{
    private const int Size = 6;
    private static readonly object Gate = new();
    private static readonly List<(string Key, ProxyConfig Config)> Items = [];

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProxyConfig, string> Pretties = new();

    /// <summary>The document written with line breaks for the diff, made once per built result (a cached result keeps it).</summary>
    public static string Pretty(ProxyConfig config) => Pretties.GetValue(config, c => Changes.Pretty(c.Json));

    public static Result<ProxyConfig> Build(Snapshot data, ProxySettings settings)
    {
        // the ranges of the shield are not part of the stored form ([JsonIgnore]) and a placeholder drops the digests that stand for them: whether there are any is part of the key
        var shield = settings.Shield;
        var key = Canonical.Digest(JsonSerializer.Serialize(data, Changes.Json) + "\n" + JsonSerializer.Serialize(settings, Changes.Json) + "\n" + (shield?.ListRanges.Count ?? 0) + "/" + (shield?.CountryRanges.Count ?? 0));
        lock (Gate)
            if (Items.FindIndex(i => i.Key == key) is >= 0 and var at) { var hit = Items[at]; Items.RemoveAt(at); Items.Add(hit); return hit.Config; }
        var built = ConfigBuilder.Build(data, settings);
        if (!built.Ok) return built;
        lock (Gate)
        {
            Items.Add((key, built.Value));
            while (Items.Count > Size) Items.RemoveAt(0);
        }
        return built;
    }
}
