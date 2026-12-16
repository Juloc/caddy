using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Caddy.Proxy;

/// <summary>One thing an app asked for, as stored in a revision's reason: what happened (<c>added</c>, <c>changed</c>, <c>removed</c>, <c>switched_off</c>, <c>adopted</c>), for which app, which host, and whether the route is protected.</summary>
public sealed record ReasonItem([property: JsonPropertyName("k")] string Kind, [property: JsonPropertyName("a")] string App, [property: JsonPropertyName("h")] string Host, [property: JsonPropertyName("p")] bool Protected);

/// <summary>What a stored reason says, without a language: a code (a reason the app makes itself, e.g. <c>shield</c>), or the things apps asked for with a count of those not named.</summary>
public sealed record ReasonData(
    [property: JsonPropertyName("c")] string? Code = null,
    [property: JsonPropertyName("i")] IReadOnlyList<ReasonItem>? Items = null,
    [property: JsonPropertyName("m")] int More = 0);

/// <summary>
/// The reason of a revision that the app itself makes (an apply caused by an app, the block lists' own apply) and the name of its actor, stored as data and not as an English sentence (I18N-01): the page says it in the reader's
/// language when it is written. A stored text that starts with <see cref="Mark"/> (a control character that nobody types into the reason field) is such data as JSON; any other text is what a person wrote and shows as it is.
/// <para>Revisions stored before this (0.3.0 and earlier) hold the English sentence; <see cref="Parse"/> recognises the exact old forms (<see cref="Legacy"/>) so they read in German too. A text that is not exactly an old form is shown as stored.</para>
/// </summary>
public static class RevisionReason
{
    /// <summary>The first character of a stored reason or actor that is data (U+001F, "unit separator").</summary>
    public const char Mark = '\u001F';

    public const string Shield = "shield", Gateways = "gateways", Setup = "setup", Boot = "boot";
    private const string LegacyShieldReason = "New data of the block lists or countries", LegacyShieldActor = "Block lists (automatic)";
    private const int MaxNamed = 5, MaxApp = 100;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The stored form of a code.</summary>
    public static string Code(string code) => Mark + JsonSerializer.Serialize(new ReasonData(Code: code), Json);

    /// <summary>The stored form of what apps asked for: at most five things are named, the others are a count.</summary>
    public static string Apps(IReadOnlyList<ReasonItem> items) =>
        Mark + JsonSerializer.Serialize(new ReasonData(Items: [.. items.Take(MaxNamed).Select(i => i with { App = i.App.Length > MaxApp ? i.App[..MaxApp] : i.App })], More: Math.Max(0, items.Count - MaxNamed)), Json);

    /// <summary>The data of a stored reason (or actor name), or null when it is a person's own text (or an old text that is not exactly an old form).</summary>
    public static ReasonData? Parse(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        if (stored[0] == Mark)
        {
            try { return JsonSerializer.Deserialize<ReasonData>(stored.AsSpan(1), Json); }
            catch (JsonException) { return null; }
        }
        return Legacy(stored);
    }

    /// <summary>The old English forms: "asked for by A: h (public)", "removed for A: h", "switched off for A: h", "and N more", joined with "; ", and the two texts of the block lists' apply.</summary>
    public static ReasonData? Legacy(string text)
    {
        if (text == LegacyShieldReason || text == LegacyShieldActor) return new(Code: Shield);
        var items = new List<ReasonItem>();
        var more = 0;
        var parts = text.Split("; ");
        for (var n = 0; n < parts.Length; n++)
        {
            var p = parts[n];
            if (p.StartsWith("and ", StringComparison.Ordinal) && p.EndsWith(" more", StringComparison.Ordinal) && n == parts.Length - 1 && items.Count > 0
                && int.TryParse(p.AsSpan(4, p.Length - 9), NumberStyles.None, CultureInfo.InvariantCulture, out var k)) { more = k; continue; }
            if (OneLegacy(p) is not { } one) return null;
            items.Add(one);
        }
        return items.Count == 0 ? null : new(Items: items, More: more);
    }

    private static ReasonItem? OneLegacy(string p)
    {
        const string Asked = "asked for by ", Removed = "removed for ", Off = "switched off for ";
        string kind, rest;
        if (p.StartsWith(Asked, StringComparison.Ordinal)) { kind = "added"; rest = p[Asked.Length..]; }
        else if (p.StartsWith(Removed, StringComparison.Ordinal)) { kind = "removed"; rest = p[Removed.Length..]; }
        else if (p.StartsWith(Off, StringComparison.Ordinal)) { kind = "switched_off"; rest = p[Off.Length..]; }
        else return null;
        var colon = rest.IndexOf(": ", StringComparison.Ordinal);
        if (colon <= 0) return null;
        var app = rest[..colon];
        var host = rest[(colon + 2)..];
        var prot = false;
        if (kind == "added")
        {
            if (host.EndsWith(" (protected)", StringComparison.Ordinal)) { prot = true; host = host[..^12]; }
            else if (host.EndsWith(" (public)", StringComparison.Ordinal)) host = host[..^9];
            else return null;
        }
        return host.Length == 0 || host.Contains(' ') ? null : new(kind, app, host, prot);
    }
}
