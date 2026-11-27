namespace Caddy.Apps;

/// <summary>
/// The limits of the door, in memory (a restart forgets them: this keeps a stolen or broken key from hammering, it is not a lock): 30 requests and 10 changes per minute per key,
/// and per address more than 10 wrong keys in a minute close the door for that address for a minute, without looking at the key again.
/// </summary>
public sealed class AppLimiter(TimeProvider clock)
{
    public const int RequestsPerMinute = 30, ChangesPerMinute = 10, WrongKeysPerMinute = 10;

    private readonly object _lock = new();
    private readonly Dictionary<string, (long Window, int Count)> _counts = [];
    private readonly Dictionary<string, DateTimeOffset> _blockedUntil = [];

    private bool Count(string bucket, int perMinute, out int retryAfter) => Count(bucket, perMinute, out retryAfter, out _);

    private bool Count(string bucket, int perMinute, out int retryAfter, out bool first)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var window = now / 60;
            retryAfter = (int)((window + 1) * 60 - now);
            if (_counts.Count > 5000) foreach (var k in _counts.Where(x => x.Value.Window < window).Select(x => x.Key).ToList()) _counts.Remove(k);
            var n = _counts.TryGetValue(bucket, out var e) && e.Window == window ? e.Count + 1 : 1;
            _counts[bucket] = (window, n);
            first = n == perMinute + 1;
            return n <= perMinute;
        }
    }

    /// <summary>Counts a request of this key; false when it is over 30 a minute.</summary>
    public bool Request(string keyId, out int retryAfter) => Count("r|" + keyId, RequestsPerMinute, out retryAfter);

    /// <summary>As <see cref="Request(string, out int)"/>; <paramref name="first"/> is true for the first request over the limit of this minute (it is written to the audit once, not for every one that follows).</summary>
    public bool Request(string keyId, out int retryAfter, out bool first) => Count("r|" + keyId, RequestsPerMinute, out retryAfter, out first);

    /// <summary>Counts a change (a PUT that creates or changes, a DELETE that removes) of this key; false when it is over 10 a minute.</summary>
    public bool Change(string keyId, out int retryAfter) => Count("c|" + keyId, ChangesPerMinute, out retryAfter);

    /// <summary>Is this address shut out for a minute because of its wrong keys?</summary>
    public bool Blocked(string address, out int retryAfter)
    {
        lock (_lock)
        {
            retryAfter = 0;
            if (!_blockedUntil.TryGetValue(address, out var until)) return false;
            var now = clock.GetUtcNow();
            if (until <= now) { _blockedUntil.Remove(address); return false; }
            retryAfter = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
            return true;
        }
    }

    /// <summary>A wrong key from this address. True when this one closed the door (the eleventh in a minute).</summary>
    public bool WrongKey(string address)
    {
        if (Count("w|" + address, WrongKeysPerMinute, out _)) return false;
        lock (_lock)
        {
            if (_blockedUntil.Count > 5000) foreach (var k in _blockedUntil.Where(x => x.Value <= clock.GetUtcNow()).Select(x => x.Key).ToList()) _blockedUntil.Remove(k);
            return _blockedUntil.TryAdd(address, clock.GetUtcNow().AddMinutes(1));
        }
    }
}
