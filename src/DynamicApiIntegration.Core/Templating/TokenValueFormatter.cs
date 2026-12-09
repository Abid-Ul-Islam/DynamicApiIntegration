using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using DynamicApiIntegration.Core.Exceptions;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>Turns token values into text with the invariant culture.</summary>
internal static class TokenValueFormatter
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Formats a value as text, or returns null for a null value.</summary>
    public static string? Format(object? value, string? format, string tokenPath)
    {
        try
        {
            return FormatCore(value, format, tokenPath);
        }
        catch (FormatException ex)
        {
            throw new TokenResolutionException($"Token '{tokenPath}' cannot be formatted with '{format}': {ex.Message}", innerException: ex);
        }
    }

    /// <summary>Formats a value as a JSON value (for a bare placeholder in a JSON template).</summary>
    public static string FormatJsonValue(object? value, string? format, string tokenPath)
    {
        if (value is null || value is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return "null";
        }

        if (format is not null)
        {
            var text = Format(value, format, tokenPath)!;
            return IsNumeric(value) && IsJsonNumber(text) ? text : JsonSerializer.Serialize(text, JsonOptions);
        }

        try
        {
            return value switch
            {
                JsonElement element => element.GetRawText(),
                string s => JsonSerializer.Serialize(s, JsonOptions),
                bool b => b ? "true" : "false",
                float or double when !double.IsFinite(Convert.ToDouble(value, CultureInfo.InvariantCulture)) =>
                    JsonSerializer.Serialize(Convert.ToString(value, CultureInfo.InvariantCulture), JsonOptions),
                _ when IsNumeric(value) => Convert.ToString(value, CultureInfo.InvariantCulture)!,
                DateTime or DateTimeOffset or Guid or TimeSpan or Enum or char or DateOnly or TimeOnly =>
                    JsonSerializer.Serialize(Format(value, null, tokenPath), JsonOptions),
                _ => JsonSerializer.Serialize(value, value.GetType(), JsonOptions),
            };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new TokenResolutionException($"Token '{tokenPath}' cannot be serialized as JSON: {ex.Message}", innerException: ex);
        }
    }

    private static string? FormatCore(object? value, string? format, string tokenPath)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonElement element:
                return FormatJsonElement(element, format, tokenPath);
            case string s:
                RejectFormat(format, tokenPath, "a string");
                return s;
            case bool b:
                RejectFormat(format, tokenPath, "a boolean");
                return b ? "true" : "false";
            case DateTime or DateTimeOffset or DateOnly or TimeOnly when format is null:
                return ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture);
            case Enum when format is null:
                return value.ToString();
            case IFormattable formattable:
                return formattable.ToString(format, CultureInfo.InvariantCulture);
            default:
                if (format is not null)
                {
                    RejectFormat(format, tokenPath, value.GetType().Name);
                }

                if (value is System.Collections.IEnumerable and not string || value.GetType().IsClass)
                {
                    try
                    {
                        return JsonSerializer.Serialize(value, value.GetType(), JsonOptions);
                    }
                    catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                    {
                        throw new TokenResolutionException($"Token '{tokenPath}' cannot be converted to text: {ex.Message}", innerException: ex);
                    }
                }

                return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    private static string? FormatJsonElement(JsonElement element, string? format, string tokenPath)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return null;
            case JsonValueKind.String when format is not null && element.TryGetDateTimeOffset(out var date):
                return date.ToString(format, CultureInfo.InvariantCulture);
            case JsonValueKind.String when format is not null && element.TryGetGuid(out var guid):
                return guid.ToString(format, CultureInfo.InvariantCulture);
            case JsonValueKind.String when format is not null && TimeSpan.TryParseExact(element.GetString(), "c", CultureInfo.InvariantCulture, out var span):
                return span.ToString(format, CultureInfo.InvariantCulture);
            case JsonValueKind.String:
                RejectFormat(format, tokenPath, "a string");
                return element.GetString();
            case JsonValueKind.Number when format is not null:
                if (element.TryGetInt64(out var integer))
                {
                    return integer.ToString(format, CultureInfo.InvariantCulture);
                }

                return element.TryGetDecimal(out var number)
                    ? number.ToString(format, CultureInfo.InvariantCulture)
                    : element.GetDouble().ToString(format, CultureInfo.InvariantCulture);
            case JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number:
                RejectFormat(format, tokenPath, "a boolean");
                return element.GetRawText();
            default:
                RejectFormat(format, tokenPath, "a JSON " + element.ValueKind.ToString().ToLowerInvariant());
                return element.GetRawText();
        }
    }

    private static void RejectFormat(string? format, string tokenPath, string kind)
    {
        if (format is not null)
        {
            throw new TokenResolutionException($"Token '{tokenPath}' is {kind} and cannot be formatted with '{format}'.");
        }
    }

    private static bool IsNumeric(object value) =>
        value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
            or JsonElement { ValueKind: JsonValueKind.Number };

    private static bool IsJsonNumber(string text)
    {
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text));
        try
        {
            return reader.Read() && reader.TokenType == JsonTokenType.Number && !reader.Read();
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
