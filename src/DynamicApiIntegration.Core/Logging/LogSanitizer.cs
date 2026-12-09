using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Logging;

/// <summary>Redaction and size limits for execution logs.</summary>
public sealed class LogSanitizerOptions
{
    /// <summary>Header names always redacted (case-insensitive).</summary>
    public ISet<string> SensitiveHeaderNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "Proxy-Authorization",
    };

    /// <summary>Header name fragments that make a header sensitive (case-insensitive).</summary>
    public IList<string> SensitiveHeaderFragments { get; } = ["secret", "token", "password"];

    /// <summary>JSON, form and query field names whose values are redacted at any depth (case-insensitive).</summary>
    public ISet<string> SensitiveFieldNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "password", "secret", "token", "apiKey", "ssn", "cardNumber", "cvv",
    };

    /// <summary>
    /// Fragments that make a JSON, form or query field sensitive. Matched case-insensitively after removing <c>_</c>,
    /// <c>-</c> and <c>.</c> from the field name, so <c>access_token</c>, <c>client-secret</c> and <c>api_key</c> match.
    /// </summary>
    public IList<string> SensitiveFieldFragments { get; } = ["password", "secret", "token", "apikey", "privatekey"];

    /// <summary>The maximum logged size of one body, and of the header collection, in UTF-8 bytes. Default 64 KB.</summary>
    public int MaxLoggedBytes { get; set; } = 64 * 1024;
}

/// <summary>Redacts and bounds what goes into execution logs.</summary>
public interface ILogSanitizer
{
    /// <summary>Redacts sensitive query parameters in a URL.</summary>
    /// <param name="url">The URL (sensitive token values should already be redacted).</param>
    /// <param name="extraSensitiveNames">More parameter names to redact, such as the API key parameter.</param>
    string? SanitizeUrl(string? url, IEnumerable<string>? extraSensitiveNames = null);

    /// <summary>Serializes headers as a JSON object of name to values, redacting sensitive names, within the size limit.</summary>
    /// <param name="headers">The headers.</param>
    string? SanitizeHeaders(IEnumerable<KeyValuePair<string, string>> headers);

    /// <summary>
    /// Redacts sensitive fields in JSON and form bodies. Other bodies are logged raw only when <paramref name="allowRaw"/>
    /// is set; otherwise only their size and content type. The result is truncated to the size limit.
    /// </summary>
    /// <param name="body">The body.</param>
    /// <param name="contentType">The body's content type.</param>
    /// <param name="allowRaw">Whether bodies that cannot be parsed may be logged as is.</param>
    string? SanitizeBody(string? body, string? contentType, bool allowRaw);

    /// <summary>Redacts known secret values and sensitive query parameters in free text such as error messages.</summary>
    /// <param name="text">The text.</param>
    /// <param name="secretValues">Values that must not appear.</param>
    /// <param name="extraSensitiveNames">More parameter names to redact.</param>
    string? SanitizeText(string? text, IEnumerable<string>? secretValues = null, IEnumerable<string>? extraSensitiveNames = null);
}

/// <summary>The default <see cref="ILogSanitizer"/>.</summary>
public sealed partial class DefaultLogSanitizer : ILogSanitizer
{
    /// <summary>Appended to truncated content.</summary>
    public const string TruncationMarker = "…[TRUNCATED]";

    private static readonly JsonSerializerOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private readonly LogSanitizerOptions _options;

    /// <summary>Creates the sanitizer.</summary>
    /// <param name="options">The options.</param>
    public DefaultLogSanitizer(LogSanitizerOptions? options = null) => _options = options ?? new LogSanitizerOptions();

    /// <inheritdoc />
    public string? SanitizeUrl(string? url, IEnumerable<string>? extraSensitiveNames = null) =>
        url is null ? null : RedactQueryParameters(url, Names(extraSensitiveNames));

    /// <inheritdoc />
    public string? SanitizeHeaders(IEnumerable<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var result = new JsonObject();
        var size = 2;
        foreach (var (name, value) in headers)
        {
            var logged = IsSensitiveHeader(name) ? Redaction.Marker : value;
            size += Encoding.UTF8.GetByteCount(name) + Encoding.UTF8.GetByteCount(logged) + 8;
            if (size > _options.MaxLoggedBytes)
            {
                result["X-Log-Truncated"] = new JsonArray("true");
                break;
            }

            if (result[name] is JsonArray values)
            {
                values.Add(logged);
            }
            else
            {
                result[name] = new JsonArray(logged);
            }
        }

        return result.ToJsonString(s_json);
    }

    /// <inheritdoc />
    public string? SanitizeBody(string? body, string? contentType, bool allowRaw)
    {
        if (string.IsNullOrEmpty(body))
        {
            return body;
        }

        var mediaType = (contentType ?? string.Empty).Split(';')[0].Trim();
        string? sanitized = null;
        if (mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
        {
            sanitized = RedactJson(body);
        }
        else if (mediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            sanitized = RedactForm(body, IsSensitiveField);
        }

        if (sanitized is null)
        {
            sanitized = allowRaw
                ? body
                : $"[body not logged: {Encoding.UTF8.GetByteCount(body)} bytes, content type '{(mediaType.Length == 0 ? "unknown" : mediaType)}']";
        }

        return Truncate(sanitized, _options.MaxLoggedBytes);
    }

    /// <inheritdoc />
    public string? SanitizeText(string? text, IEnumerable<string>? secretValues = null, IEnumerable<string>? extraSensitiveNames = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        foreach (var secret in (secretValues ?? []).Where(s => s.Length >= 3).Distinct().OrderByDescending(s => s.Length))
        {
            text = text.Replace(secret, Redaction.Marker, StringComparison.Ordinal);
            var escaped = Uri.EscapeDataString(secret);
            if (escaped != secret)
            {
                text = text.Replace(escaped, Redaction.Marker, StringComparison.Ordinal);
            }
        }

        return RedactQueryParameters(text, Names(extraSensitiveNames));
    }

    /// <summary>Truncates text to a UTF-8 byte limit without splitting a character, appending <see cref="TruncationMarker"/>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxBytes">The byte limit.</param>
    public static string Truncate(string text, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        var chars = new char[maxBytes];
        var count = Encoding.UTF8.GetDecoder().GetChars(bytes, 0, maxBytes, chars, 0, flush: false);
        return new string(chars, 0, count) + TruncationMarker;
    }

    private bool IsSensitiveHeader(string name) =>
        _options.SensitiveHeaderNames.Contains(name) || _options.SensitiveHeaderFragments.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase));

    private Func<string, bool> Names(IEnumerable<string>? extra)
    {
        var names = new HashSet<string>(extra ?? [], StringComparer.OrdinalIgnoreCase);
        return name => names.Contains(name) || IsSensitiveField(name);
    }

    private bool IsSensitiveField(string name)
    {
        if (_options.SensitiveFieldNames.Contains(name))
        {
            return true;
        }

        var normalized = name.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal);
        return _options.SensitiveFieldFragments.Any(f => normalized.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    private string? RedactJson(string body)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }

        Redact(root);
        return root?.ToJsonString(s_json) ?? "null";

        void Redact(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var name in obj.Select(p => p.Key).ToList())
                    {
                        if (IsSensitiveField(name))
                        {
                            obj[name] = Redaction.Marker;
                        }
                        else
                        {
                            Redact(obj[name]);
                        }
                    }

                    break;
                case JsonArray array:
                    foreach (var item in array)
                    {
                        Redact(item);
                    }

                    break;
            }
        }
    }

    private static string RedactForm(string body, Func<string, bool> isSensitive) =>
        string.Join('&', body.Split('&').Select(pair =>
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            var name = eq < 0 ? pair : pair[..eq];
            return eq >= 0 && isSensitive(Decode(name)) ? name + "=" + Redaction.Marker : pair;
        }));

    private static string RedactQueryParameters(string text, Func<string, bool> isSensitive) =>
        QueryParameter().Replace(text, m => isSensitive(Decode(m.Groups["name"].Value)) ? m.Groups["prefix"].Value + m.Groups["name"].Value + "=" + Redaction.Marker : m.Value);

    private static string Decode(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    [GeneratedRegex("(?<prefix>[?&])(?<name>[^=&?#\\s\"'<>]+)=(?<value>[^&#\\s\"'<>]*)")]
    private static partial Regex QueryParameter();
}
