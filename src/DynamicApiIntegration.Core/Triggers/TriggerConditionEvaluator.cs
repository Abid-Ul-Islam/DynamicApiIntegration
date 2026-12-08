using System.Collections.Concurrent;
using System.Text.Json;
using DynamicApiIntegration.Core.Conditions;

namespace DynamicApiIntegration.Core.Triggers;

/// <summary>Decides whether an event payload satisfies a trigger condition.</summary>
public interface ITriggerConditionEvaluator
{
    /// <summary>Evaluates a condition.</summary>
    /// <param name="conditionJson">The condition; null or blank means "always".</param>
    /// <param name="payload">The event payload.</param>
    /// <exception cref="InvalidConditionException">The condition is malformed or exceeds a limit.</exception>
    bool Evaluate(string? conditionJson, JsonElement payload);
}

/// <summary>
/// Evaluates the JSON condition tree (<c>{"and":[{"path":"order.total","op":"gt","value":100}]}</c>) with depth and
/// node limits. Parsed conditions are cached.
/// </summary>
public sealed class JsonPathTriggerConditionEvaluator : ITriggerConditionEvaluator
{
    private const int MaxCachedConditions = 1024;
    private readonly ConcurrentDictionary<string, JsonCondition> _cache = new(StringComparer.Ordinal);
    private readonly JsonConditionLimits _limits;

    /// <summary>Creates the evaluator.</summary>
    /// <param name="limits">The depth and node limits; defaults 32 and 256.</param>
    public JsonPathTriggerConditionEvaluator(JsonConditionLimits? limits = null) => _limits = limits ?? JsonConditionLimits.Default;

    /// <inheritdoc />
    public bool Evaluate(string? conditionJson, JsonElement payload)
    {
        if (string.IsNullOrWhiteSpace(conditionJson))
        {
            return true;
        }

        if (!_cache.TryGetValue(conditionJson, out var condition))
        {
            condition = JsonCondition.Parse(conditionJson, _limits);
            if (_cache.Count >= MaxCachedConditions)
            {
                _cache.Clear();
            }

            _cache[conditionJson] = condition;
        }

        return condition.Evaluate(payload);
    }
}
