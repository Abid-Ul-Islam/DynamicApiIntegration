using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>The default sensitive header names, redacted in results and logs.</summary>
public static class SensitiveHeaders
{
    private static readonly HashSet<string> s_names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "Proxy-Authorization",
    };

    private static readonly string[] s_fragments = ["secret", "token", "password"];

    /// <summary>Returns whether a header name is sensitive by default.</summary>
    /// <param name="name">The header name.</param>
    public static bool IsSensitive(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return s_names.Contains(name) || s_fragments.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Copies the response and content headers, redacting sensitive values.</summary>
    /// <param name="response">The response.</param>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Sanitize(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var all = response.Headers.NonValidated.Concat(response.Content.Headers.NonValidated);
        foreach (var (name, values) in all)
        {
            result[name] = IsSensitive(name) ? [Redaction.Marker] : values.ToList();
        }

        return result;
    }
}
