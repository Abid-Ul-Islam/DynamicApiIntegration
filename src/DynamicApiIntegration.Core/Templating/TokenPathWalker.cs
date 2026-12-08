using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>Follows a token path into a value: dictionaries, lists, <see cref="JsonElement"/>s and public properties.</summary>
internal static class TokenPathWalker
{
    private static readonly ConcurrentDictionary<(Type, string), PropertyInfo?> s_properties = new();

    /// <summary>
    /// Finds the token for a placeholder. The longest dotted prefix that names a token wins, so both a flat token
    /// named <c>Order.Total</c> and a token <c>Order</c> with a <c>Total</c> member resolve <c>{{Order.Total}}</c>.
    /// </summary>
    public static bool TryResolve(TokenSet tokens, IReadOnlyList<TokenPathPart> path, out object? value, out bool isSensitive)
    {
        var namePrefix = 0;
        while (namePrefix < path.Count && path[namePrefix].Name is not null)
        {
            namePrefix++;
        }

        for (var length = namePrefix; length >= 1; length--)
        {
            var key = string.Join('.', path.Take(length).Select(p => p.Name));
            if (tokens.TryGet(key, out var token) && TryWalk(token.Value, path, length, out value))
            {
                isSensitive = token.IsSensitive;
                return true;
            }
        }

        value = null;
        isSensitive = false;
        return false;
    }

    private static bool TryWalk(object? current, IReadOnlyList<TokenPathPart> path, int start, out object? value)
    {
        for (var i = start; i < path.Count; i++)
        {
            var part = path[i];
            if (current is null || !(part.Name is not null ? TryMember(current, part.Name, out current) : TryIndex(current, part.Index!.Value, out current)))
            {
                value = null;
                return false;
            }
        }

        value = current;
        return true;
    }

    private static bool TryMember(object target, string name, out object? value)
    {
        switch (target)
        {
            case JsonElement { ValueKind: JsonValueKind.Object } element:
                if (element.TryGetProperty(name, out var property))
                {
                    value = property;
                    return true;
                }

                foreach (var candidate in element.EnumerateObject())
                {
                    if (candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = candidate.Value;
                        return true;
                    }
                }

                break;
            case JsonElement:
                break;
            case IDictionary dictionary:
                if (dictionary.Contains(name))
                {
                    value = dictionary[name];
                    return true;
                }

                foreach (DictionaryEntry entry in dictionary)
                {
                    if (entry.Key is string key && key.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = entry.Value;
                        return true;
                    }
                }

                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var (key, pairValue) in pairs)
                {
                    if (key.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = pairValue;
                        return true;
                    }
                }

                break;
            case string:
                break;
            default:
                var info = s_properties.GetOrAdd((target.GetType(), name), static key =>
                    key.Item1.GetProperty(key.Item2, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) is { } p
                        && p.GetIndexParameters().Length == 0 && p.CanRead ? p : null);
                if (info is not null)
                {
                    value = info.GetValue(target);
                    return true;
                }

                break;
        }

        value = null;
        return false;
    }

    private static bool TryIndex(object target, int index, out object? value)
    {
        switch (target)
        {
            case JsonElement { ValueKind: JsonValueKind.Array } element when index < element.GetArrayLength():
                value = element[index];
                return true;
            case JsonElement:
            case string:
                break;
            case IList list when index < list.Count:
                value = list[index];
                return true;
        }

        value = null;
        return false;
    }
}
