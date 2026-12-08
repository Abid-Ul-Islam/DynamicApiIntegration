using System.Globalization;
using System.Text.Json;

namespace DynamicApiIntegration.Core.Conditions;

/// <summary>Dot-separated paths into a JSON payload (<c>order.items.0.sku</c>); numeric segments index arrays.</summary>
public static class JsonPayloadPath
{
    /// <summary>Finds the element at a path.</summary>
    /// <param name="document">The payload root.</param>
    /// <param name="path">The dot-separated path.</param>
    /// <param name="target">The element found.</param>
    /// <returns>Whether the path exists.</returns>
    public static bool TryResolve(JsonElement document, string path, out JsonElement target)
    {
        ArgumentNullException.ThrowIfNull(path);
        var segments = path.Split('.');
        if (segments.Any(s => s.Length == 0))
        {
            target = default;
            return false;
        }

        return TryResolve(document, segments, out target);
    }

    internal static bool TryResolve(JsonElement document, string[] segments, out JsonElement target)
    {
        target = document;
        foreach (var segment in segments)
        {
            if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty(segment, out var next))
            {
                target = next;
            }
            else if (target.ValueKind == JsonValueKind.Array
                && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                && index < target.GetArrayLength())
            {
                target = target[index];
            }
            else
            {
                return false;
            }
        }

        return true;
    }
}
