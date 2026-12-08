using System.Globalization;

namespace DynamicApiIntegration.Core.Validation;

/// <summary>Parses comma-separated HTTP status code lists such as <c>408,429,500</c>.</summary>
public static class StatusCodeList
{
    /// <summary>Parses a list. Every entry must be an integer from 100 to 599; whitespace around entries is ignored.</summary>
    /// <param name="value">The list text.</param>
    /// <param name="codes">The parsed codes.</param>
    /// <param name="invalidEntry">The first entry that could not be parsed, or null.</param>
    public static bool TryParse(string value, out IReadOnlyList<int> codes, out string? invalidEntry)
    {
        ArgumentNullException.ThrowIfNull(value);
        var result = new List<int>();
        foreach (var raw in value.Split(','))
        {
            var entry = raw.Trim();
            if (!int.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var code) || code is < 100 or > 599)
            {
                codes = [];
                invalidEntry = entry;
                return false;
            }

            result.Add(code);
        }

        codes = result;
        invalidEntry = null;
        return true;
    }
}
