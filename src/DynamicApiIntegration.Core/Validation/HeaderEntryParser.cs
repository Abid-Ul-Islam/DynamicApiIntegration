using System.Text.Json;
using System.Text.Json.Serialization;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Validation;

/// <summary>Parses and checks the JSON arrays stored in <c>ExtraHeadersJson</c> fields.</summary>
public static class HeaderEntryParser
{
    private static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Parses a header array. Null or whitespace means no headers.</summary>
    /// <param name="json">The JSON text.</param>
    /// <exception cref="JsonException">The JSON is malformed or is not an array of header objects.</exception>
    public static IReadOnlyList<HeaderEntry> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var entries = JsonSerializer.Deserialize<List<HeaderEntry?>>(json, s_options)
            ?? throw new JsonException("Expected a JSON array of header objects, found null.");
        if (entries.Any(e => e is null))
        {
            throw new JsonException("Header entries must not be null.");
        }

        return entries!;
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a valid HTTP header field name (a non-empty RFC 9110 token, so no
    /// whitespace, separators or control characters).
    /// </summary>
    /// <param name="name">The header name.</param>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name.All(IsTokenChar);

    /// <summary>Whether <paramref name="value"/> contains a control character (CR, LF, NUL and the rest; tab is allowed).</summary>
    /// <param name="value">The header value.</param>
    public static bool ContainsControlCharacter(string? value) =>
        value is not null && value.Any(c => char.IsControl(c) && c != '\t');

    private static bool IsTokenChar(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
            or '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';
}
