using System.Security.Cryptography;
using System.Text;
using Base.Core;

namespace Caddy.Apps;

/// <summary>
/// The key of an app: <c>cdy_&lt;id&gt;_&lt;secret&gt;</c>. The id is visible (it names the key in the audit and in the owner's list); the secret is 256 random bits. Only the SHA-256 of
/// the whole key is stored and it is compared in constant time (CODE-03: the primitives of .NET, nothing of our own).
/// </summary>
public static class AppKeys
{
    public const string Prefix = "cdy_";
    public const int MaxLength = 120;

    /// <summary>A new key. <paramref name="keyId"/> is given when a key is rotated: the id stays, the secret is new.</summary>
    public static (string Key, string KeyId, byte[] Hash) Create(string? keyId = null)
    {
        var id = keyId ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(5));   // hex: no underscore, so the key splits cleanly
        var key = $"{Prefix}{id}_{Ids.Token(32)}";
        return (key, id, Hash(key));
    }

    public static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    /// <summary>The key id of a presented key, or null when it does not have the shape. The secret may contain an underscore, the id never does.</summary>
    public static string? KeyIdOf(string? key)
    {
        if (key is null || key.Length > MaxLength || !key.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var parts = key.Split('_', 3);
        return parts.Length == 3 && parts[1].Length is >= 6 and <= 24 && parts[1].All(char.IsAsciiHexDigitLower) && parts[2].Length > 0 ? parts[1] : null;
    }

    /// <summary>The key of an <c>Authorization: Bearer</c> header, or null.</summary>
    public static string? FromHeader(string? header) =>
        header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && header[7..].Trim() is { Length: > 0 and <= MaxLength } k ? k : null;

    /// <summary>Does the presented key hash to the stored value? Constant time; a missing stored value never matches.</summary>
    public static bool Matches(string key, byte[]? stored) => stored is { Length: 32 } && CryptographicOperations.FixedTimeEquals(Hash(key), stored);
}
