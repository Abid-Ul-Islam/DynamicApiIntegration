using System.Globalization;
using System.Text.Json;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Conditions;

/// <summary>Limits for parsing a condition.</summary>
public sealed class JsonConditionLimits
{
    /// <summary>The maximum nesting depth of <c>and</c>/<c>or</c> groups. Default 32.</summary>
    public int MaxDepth { get; init; } = 32;

    /// <summary>The maximum number of nodes (groups and comparisons). Default 256.</summary>
    public int MaxNodes { get; init; } = 256;

    /// <summary>The default limits.</summary>
    public static JsonConditionLimits Default { get; } = new();
}

/// <summary>A condition is malformed or exceeds a limit (category <see cref="ErrorCategory.TriggerEvaluation"/>).</summary>
public class InvalidConditionException : DynamicApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause, if any.</param>
    public InvalidConditionException(string message, Exception? innerException = null)
        : base(ErrorCategory.TriggerEvaluation, message, innerException)
    {
    }
}

/// <summary>
/// A declarative condition over a JSON document, written as a JSON tree:
/// <c>{"and":[{"path":"order.total","op":"gt","value":100},{"or":[...]}]}</c>.
/// Operators: <c>eq</c>, <c>neq</c>, <c>in</c>, <c>notIn</c>, <c>gt</c>, <c>gte</c>, <c>lt</c>, <c>lte</c>, <c>contains</c>, <c>exists</c>.
/// A comparison on a missing field is false (<c>exists</c> is false). The whole tree is validated when parsed.
/// </summary>
public sealed class JsonCondition
{
    private readonly Node _root;

    private JsonCondition(Node root) => _root = root;

    /// <summary>Parses and validates a condition.</summary>
    /// <param name="json">The condition JSON.</param>
    /// <param name="limits">Limits; <see cref="JsonConditionLimits.Default"/> when null.</param>
    /// <exception cref="InvalidConditionException">The condition is malformed or exceeds a limit.</exception>
    public static JsonCondition Parse(string json, JsonConditionLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        limits ??= JsonConditionLimits.Default;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = (limits.MaxDepth * 2) + 4 });
        }
        catch (JsonException ex)
        {
            throw new InvalidConditionException("The condition is not valid JSON or is nested too deeply.", ex);
        }

        using (document)
        {
            var nodes = 0;
            return new JsonCondition(ParseNode(document.RootElement, 1, ref nodes, limits));
        }
    }

    /// <summary>Evaluates the condition against a document.</summary>
    /// <param name="document">The JSON document.</param>
    public bool Evaluate(JsonElement document) => _root.Evaluate(document);

    private static Node ParseNode(JsonElement element, int depth, ref int nodes, JsonConditionLimits limits)
    {
        if (depth > limits.MaxDepth)
        {
            throw new InvalidConditionException($"The condition is nested deeper than {limits.MaxDepth} levels.");
        }

        if (++nodes > limits.MaxNodes)
        {
            throw new InvalidConditionException($"The condition has more than {limits.MaxNodes} nodes.");
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidConditionException("Each condition node must be a JSON object.");
        }

        if (element.TryGetProperty("and", out var and) || element.TryGetProperty("or", out and))
        {
            var isAnd = element.TryGetProperty("and", out _);
            if (CountProperties(element) != 1 || and.ValueKind != JsonValueKind.Array || and.GetArrayLength() == 0)
            {
                throw new InvalidConditionException("An 'and'/'or' node must have exactly one property holding a non-empty array.");
            }

            var children = new List<Node>();
            foreach (var child in and.EnumerateArray())
            {
                children.Add(ParseNode(child, depth + 1, ref nodes, limits));
            }

            return new GroupNode(isAnd, children);
        }

        if (!element.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(path.GetString()))
        {
            throw new InvalidConditionException("A comparison needs a non-empty string 'path'.");
        }

        if (!element.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String)
        {
            throw new InvalidConditionException("A comparison needs a string 'op'.");
        }

        var hasValue = element.TryGetProperty("value", out var value);
        var opText = op.GetString()!;
        var segments = path.GetString()!.Split('.');
        if (segments.Any(s => s.Length == 0))
        {
            throw new InvalidConditionException($"The path '{path.GetString()}' has an empty segment.");
        }

        switch (opText)
        {
            case "exists":
                if (hasValue && value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new InvalidConditionException("The 'exists' value, if given, must be true or false.");
                }

                return new ComparisonNode(segments, opText, hasValue ? value.Clone() : default);
            case "in" or "notIn":
                if (!hasValue || value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(v => !IsScalar(v)))
                {
                    throw new InvalidConditionException($"The '{opText}' value must be an array of scalar values.");
                }

                return new ComparisonNode(segments, opText, value.Clone());
            case "eq" or "neq" or "gt" or "gte" or "lt" or "lte" or "contains":
                if (!hasValue || !IsScalar(value))
                {
                    throw new InvalidConditionException($"The '{opText}' value must be a string, number, boolean or null.");
                }

                return new ComparisonNode(segments, opText, value.Clone());
            default:
                throw new InvalidConditionException($"Unknown operator '{opText}'.");
        }
    }

    private static int CountProperties(JsonElement element) => element.EnumerateObject().Count();

    private static bool IsScalar(JsonElement value) =>
        value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null;

    private abstract class Node
    {
        public abstract bool Evaluate(JsonElement document);
    }

    private sealed class GroupNode(bool isAnd, List<Node> children) : Node
    {
        public override bool Evaluate(JsonElement document) =>
            isAnd ? children.TrueForAll(c => c.Evaluate(document)) : children.Exists(c => c.Evaluate(document));
    }

    private sealed class ComparisonNode(string[] path, string op, JsonElement value) : Node
    {
        public override bool Evaluate(JsonElement document)
        {
            var found = TryWalk(document, out var target);
            if (op == "exists")
            {
                var expected = value.ValueKind != JsonValueKind.False;
                return found == expected;
            }

            if (!found)
            {
                return false;
            }

            return op switch
            {
                "eq" => ValuesEqual(target, value),
                "neq" => !ValuesEqual(target, value),
                "in" => value.EnumerateArray().Any(v => ValuesEqual(target, v)),
                "notIn" => !value.EnumerateArray().Any(v => ValuesEqual(target, v)),
                "gt" => Compare(target, value) is > 0,
                "gte" => Compare(target, value) is >= 0,
                "lt" => Compare(target, value) is < 0,
                "lte" => Compare(target, value) is <= 0,
                "contains" => Contains(target, value),
                _ => false,
            };
        }

        private bool TryWalk(JsonElement document, out JsonElement target)
        {
            target = document;
            foreach (var segment in path)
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

        private static bool ValuesEqual(JsonElement a, JsonElement b)
        {
            if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
            {
                return CompareNumbers(a, b) == 0;
            }

            return a.ValueKind == b.ValueKind && a.ValueKind switch
            {
                JsonValueKind.String => string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal),
                JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
                _ => false,
            };
        }

        private static int? Compare(JsonElement a, JsonElement b)
        {
            if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
            {
                return CompareNumbers(a, b);
            }

            if (a.ValueKind == JsonValueKind.String && b.ValueKind == JsonValueKind.String)
            {
                return string.CompareOrdinal(a.GetString(), b.GetString());
            }

            return null;
        }

        private static int CompareNumbers(JsonElement a, JsonElement b) =>
            a.TryGetDecimal(out var x) && b.TryGetDecimal(out var y) ? x.CompareTo(y) : a.GetDouble().CompareTo(b.GetDouble());

        private static bool Contains(JsonElement target, JsonElement value) => target.ValueKind switch
        {
            JsonValueKind.String => value.ValueKind == JsonValueKind.String && target.GetString()!.Contains(value.GetString()!, StringComparison.Ordinal),
            JsonValueKind.Array => target.EnumerateArray().Any(e => ValuesEqual(e, value)),
            _ => false,
        };
    }
}
