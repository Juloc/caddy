namespace Caddy.Proxy;

/// <summary>
/// Whether the configuration the proxy runs was made by an older form of <see cref="ConfigBuilder"/> than this version of the app (decision of 2026-12-11, the proxy's own log). The data did not change, so the "changes waiting" count says nothing
/// and the proxy is not drifted; the builder's output is just different (a new log, a new handler). The start asks once: the live revision's data and settings built again must give the live digest. In memory only; it names the digest it was
/// asked for, so after any apply (another digest) it says "not behind" until the next start, and an apply is always made by the current builder.
/// </summary>
public sealed class ConfigFreshness
{
    private readonly object _gate = new();
    private (string Digest, bool Behind)? _known;

    public void Set(string liveDigest, bool behind) { lock (_gate) _known = (liveDigest, behind); }

    /// <summary>True when the proxy runs <paramref name="liveDigest"/> and the builder of this version would build another document from the same data and settings.</summary>
    public bool Behind(string? liveDigest) { lock (_gate) return _known is { } k && liveDigest is not null && k.Digest == liveDigest && k.Behind; }

    /// <summary>The check itself: the live revision's data and settings through today's builder against the digest the proxy runs. Null when it cannot be told (an adopted proxy, no settings kept, a document that does not build).</summary>
    public static bool? Compare(Snapshot? data, ProxySettings? settings, string liveDigest)
    {
        if (data is null || settings is null) return null;
        var built = ConfigBuilder.Build(data, settings);
        return built.Ok ? built.Value.Digest != liveDigest : null;
    }
}
