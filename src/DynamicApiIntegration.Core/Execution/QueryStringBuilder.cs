using System.Text;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>Appends parameters to a query string, keeping existing parameters unchanged.</summary>
public static class QueryStringBuilder
{
    /// <summary>Appends URL-encoded parameters to a query (with or without a leading '?').</summary>
    /// <param name="query">The existing query, or null.</param>
    /// <param name="parameters">The parameters to append.</param>
    /// <returns>The combined query without a leading '?'.</returns>
    public static string Append(string? query, IEnumerable<KeyValuePair<string, string>> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var result = new StringBuilder((query ?? string.Empty).TrimStart('?'));
        foreach (var (name, value) in parameters)
        {
            if (result.Length > 0 && result[^1] != '&')
            {
                result.Append('&');
            }

            result.Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value ?? string.Empty));
        }

        return result.ToString();
    }
}
