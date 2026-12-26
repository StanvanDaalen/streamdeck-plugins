using System.Text;
using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>
/// Repairs names in the settings whose UTF-8 was once read as Windows-1252 and saved again, possibly several times over:
/// "ã€”ðŸª´ã€•Lounge" → "〔🪴〕Lounge".
/// </summary>
internal static class NameRepair
{
    private static readonly Encoding Windows = CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    /// <summary>The text as it was meant; text that is fine is not valid when read back this way, so it stays as it is.</summary>
    public static string Text(string text)
    {
        for (int i = 0; i < 6 && text.Any(c => c > 127); i++)
        {
            try { text = Utf8.GetString(Windows.GetBytes(text)); }
            catch (ArgumentException) { break; }   // EncoderFallbackException and DecoderFallbackException
        }
        return text;
    }

    /// <summary>Repairs every text in the settings; true when something changed.</summary>
    public static bool Settings(JsonNode? node)
    {
        bool changed = false;
        if (node is JsonObject o)
            foreach (var key in o.Select(p => p.Key).ToList())
            {
                if (Repaired(o[key]) is { } text) { o[key] = text; changed = true; }
                else changed |= Settings(o[key]);
            }
        else if (node is JsonArray a)
            for (int i = 0; i < a.Count; i++)
            {
                if (Repaired(a[i]) is { } text) { a[i] = text; changed = true; }
                else changed |= Settings(a[i]);
            }
        return changed;
    }

    private static string? Repaired(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && Text(s) is var text && text != s ? text : null;
}
