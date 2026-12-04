using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Caddy.Proxy;

/// <summary>
/// The one written form of a JSON document: keys sorted (ordinal), no white space. The same data always gives the same bytes, and what Caddy
/// returns from <c>GET /config/</c> can be brought into the same form and compared byte for byte (ARCHITECTURE.md, section 2).
/// </summary>
public static class Canonical
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

    public static string Write(JsonNode? node)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Options)) Write(w, node);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>A document from outside (Caddy's answer) in canonical form.</summary>
    public static string Normalize(string json) => Write(JsonNode.Parse(json));

    public static string Digest(string canonical) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    private static void Write(Utf8JsonWriter w, JsonNode? node)
    {
        switch (node)
        {
            case null: w.WriteNullValue(); break;
            case JsonObject o:
                w.WriteStartObject();
                foreach (var (key, value) in o.OrderBy(p => p.Key, StringComparer.Ordinal)) { w.WritePropertyName(key); Write(w, value); }
                w.WriteEndObject();
                break;
            case JsonArray a:
                w.WriteStartArray();
                foreach (var item in a) Write(w, item);
                w.WriteEndArray();
                break;
            default: node.WriteTo(w); break;
        }
    }
}
